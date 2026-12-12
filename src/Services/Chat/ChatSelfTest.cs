using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using Maison.Controls;
using Maison.Models;
using Maison.Services.AirLlm;

namespace Maison.Services.Chat;

/// <summary>
/// <c>--selftest &lt;dir&gt; --chat</c>: shows the chat page in a window, sends a message through the real hub and page,
/// writes <c>chat-reply.png</c> and <c>chat-sidebar.png</c> and reports what happened. Uses the installed main model when
/// there is one, and a stub reply otherwise.
/// </summary>
public static class ChatSelfTest
{
    private sealed class StubBackend : IChatBackend
    {
        public async IAsyncEnumerable<StreamEvent> StreamAsync(string baseUrl, string model, IReadOnlyList<BackendMessage> messages,
            [EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var word in new[] { "Hello ", "from ", "the ", "**self-test**", ".\n\n", "- one\n", "- two\n" })
            {
                await Task.Delay(120, ct);
                yield return new ContentDelta(word);
            }
            yield return new StreamDone(10, 8);
        }

        public Task<string> CompleteAsync(string baseUrl, string model, string prompt, CancellationToken ct) => Task.FromResult("Self-test greeting");
    }

    public static async Task<string> RunAsync(string dir, string preferredModel)
    {
        var chats = Path.Combine(dir, "chats");
        if (Directory.Exists(chats)) Directory.Delete(chats, true);

        string? model = null;
        try
        {
            var models = await OllamaClient.GetModelsAsync();
            // The main model; otherwise the smallest one that can chat (not an embedding model).
            var chatty = models.Where(m => !m.Name.Contains("embed", StringComparison.OrdinalIgnoreCase)
                                           && (m.Capabilities.Length == 0 || m.Capabilities.Contains("completion")));
            model = models.FirstOrDefault(m => m.Name == preferredModel)?.Name ?? chatty.OrderBy(m => m.Size).FirstOrDefault()?.Name;
        }
        catch { /* no Ollama: use the stub */ }

        // With a big model picked the message must reach its engine, so the in-process stub is never used then.
        bool big = AirLlm.AirLlm.ChatActive;
        IChatBackend backend = model is null && !big ? new StubBackend() : new OllamaChatBackend();
        var env = AirLlmRouting.Wrap(new ChatEnvironment(
            Model: () => Task.FromResult<(string BaseUrl, string Model, int Ctx)?>((OllamaClient.BaseUrl, model ?? "stub", 8192)),
            HasVision: _ => Task.FromResult(false),
            ReadLinks: () => false,
            PoolUrlFor: _ => OllamaClient.BaseUrl));
        using var hub = new ChatHub(new ChatStore(chats), new WaterMeter(Path.Combine(chats, "water.json")), backend, env);

        var sidebar = false;
        ChatViewer? viewer = null;
        viewer = new ChatViewer(() => new ChatLink(hub, json => viewer!.Post(json),
            () => ChatStatus.Describe(true, false, "", null), null, () => sidebar, open => sidebar = open));
        var win = new Window
        {
            Title = "maison chat self-test",
            Width = 900, Height = 650,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = viewer,
        };
        win.Show();
        try
        {
            await viewer.StartAsync();
            var ready = await WaitAsync(viewer, "window.maisonTest && maisonTest.ready", TimeSpan.FromSeconds(15));
            if (!ready) { await viewer.CaptureAsync(Path.Combine(dir, "chat-notready.png")); return "CHAT: page did not become ready " + await viewer.EvalAsync("document.readyState + ' ' + location.href.slice(0, 60) + ' ' + (window.__errs ? JSON.stringify(window.__errs) : 'no __errs') + ' ' + document.body.innerHTML.length"); }
            await Task.Delay(500);
            await viewer.CaptureAsync(Path.Combine(dir, "chat-empty.png"));

            await viewer.EvalAsync("maisonTest.send('Say hello in five words.')");
            var done = await WaitAsync(viewer, "(() => { const s = JSON.parse(maisonTest.state()); return !s.busy && s.count >= 2 && (!!s.reply || !!s.error); })()", TimeSpan.FromSeconds(120));
            await Task.Delay(1500);   // the title call and list refresh
            var state = await StateAsync(viewer);
            await viewer.CaptureAsync(Path.Combine(dir, "chat-reply.png"));

            await viewer.EvalAsync("maisonTest.toggleSidebar()");
            await Task.Delay(800);   // the slide
            var open = await StateAsync(viewer);
            await viewer.CaptureAsync(Path.Combine(dir, "chat-sidebar.png"));

            // Big model: a second message must be answered too, and the reply has to be the engine's own.
            var bigResult = "";
            if (big)
            {
                await viewer.EvalAsync("maisonTest.send('And once more.')");
                var again = await WaitAsync(viewer, "(() => { const s = JSON.parse(maisonTest.state()); return !s.busy && s.count >= 4 && !!s.reply; })()", TimeSpan.FromSeconds(120));
                var second = Str(await StateAsync(viewer), "reply");
                // Only the stub engine's words are known in advance; a real model just has to answer.
                var stub = AirLlmSidecar.StubPython is not null;
                var first = Str(state, "reply");
                bigResult = $" bigEngine={AirLlmSidecar.BaseUrl is not null && first.Length > 0 && (!stub || first.Contains("stub reply to: Say hello"))}" +
                    $" secondAnswered={again && second.Length > 0 && second != first && (!stub || second.Contains("And once more"))}";
                bigResult += $" title=\"{hub.List(null).FirstOrDefault()?.Title}\"";
            }

            var reply = state.TryGetProperty("reply", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()! : "";
            var error = state.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null;
            var saved = Directory.Exists(chats) && Directory.EnumerateFiles(chats, "*.json").Any(f => Path.GetFileName(f) != "water.json");
            return $"CHAT: replied={done && reply.Length > 0 && error is null} saved={saved} chars={reply.Length} model={(big ? AppConfig.Current.AirLlmActiveModel : model ?? "stub")} " +
                   $"pill=\"{Str(state, "pill")}\" footer=\"{Str(state, "footer")}\" water=\"{Str(state, "water")}\" " +
                   $"sidebarOpened={open.GetProperty("railOpen").GetBoolean()} listItems={open.GetProperty("listItems").GetInt32()} " +
                   $"pageErrors={state.GetProperty("errs").GetArrayLength()}" + (error is null ? "" : $" error=\"{error}\"") + bigResult;
        }
        finally
        {
            win.Close();
            viewer.Dispose();
        }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static async Task<JsonElement> StateAsync(ChatViewer v)
    {
        var json = JsonSerializer.Deserialize<string>(await v.EvalAsync("maisonTest.state()")) ?? "{}";
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static async Task<bool> WaitAsync(ChatViewer v, string js, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            try { if (await v.EvalAsync(js) == "true") return true; } catch { /* page still loading */ }
            await Task.Delay(300);
        }
        return false;
    }
}
