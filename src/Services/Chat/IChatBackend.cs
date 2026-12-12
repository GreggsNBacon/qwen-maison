using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.IO;

namespace Maison.Services.Chat;

/// <summary>One message sent to a chat backend; <see cref="Images"/> are raw image bytes.</summary>
public sealed record BackendMessage(string Role, string Content, IReadOnlyList<byte[]> Images);

/// <summary>One piece of a streamed reply.</summary>
public abstract record StreamEvent;
public sealed record ContentDelta(string Text) : StreamEvent;
public sealed record ThinkingDelta(string Text) : StreamEvent;
public sealed record StreamDone(int PromptTokens, int ReplyTokens) : StreamEvent;

/// <summary>Where chat replies come from. <c>baseUrl</c> is local Ollama or an AI-pool relay address.</summary>
public interface IChatBackend
{
    IAsyncEnumerable<StreamEvent> StreamAsync(string baseUrl, string model, IReadOnlyList<BackendMessage> messages, CancellationToken ct);
    Task<string> CompleteAsync(string baseUrl, string model, string prompt, CancellationToken ct);
}

/// <summary>Streams chat from Ollama's <c>/api/chat</c> (NDJSON).</summary>
public sealed class OllamaChatBackend : IChatBackend
{
    private static readonly ConcurrentDictionary<string, HttpClient> Clients = new();

    // No BaseAddress: relay URLs carry a path (/s/<id>) that a rooted Uri would drop.
    private static HttpClient ClientFor(string baseUrl) =>
        Clients.GetOrAdd(baseUrl.TrimEnd('/'), _ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });

    private static string ChatUrl(string baseUrl) => baseUrl.TrimEnd('/') + "/api/chat";

    public async IAsyncEnumerable<StreamEvent> StreamAsync(string baseUrl, string model, IReadOnlyList<BackendMessage> messages,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var body = new
        {
            model,
            messages = messages.Select(m => new
            {
                role = m.Role,
                content = m.Content,
                images = m.Images.Select(Convert.ToBase64String).ToArray(),
            }).ToArray(),
            stream = true,
            keep_alive = "30m",
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, ChatUrl(baseUrl)) { Content = JsonContent.Create(body) };
        using var resp = await ClientFor(baseUrl).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorTextAsync(resp, ct));

        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
            foreach (var ev in ParseLine(line))
                yield return ev;
    }

    public async Task<string> CompleteAsync(string baseUrl, string model, string prompt, CancellationToken ct)
    {
        var body = new
        {
            model,
            messages = new[] { new { role = "user", content = prompt } },
            stream = false,
            think = false,
            keep_alive = "30m",
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, ChatUrl(baseUrl)) { Content = JsonContent.Create(body) };
        using var resp = await ClientFor(baseUrl).SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorTextAsync(resp, ct));
        var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (doc.TryGetProperty("error", out var err)) throw new InvalidOperationException(err.GetString());
        return doc.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
    }

    /// <summary>Turns one NDJSON line into events (thinking, then content, then done). Blank lines yield nothing; an <c>error</c> field throws.</summary>
    internal static IEnumerable<StreamEvent> ParseLine(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) yield break;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err))
            throw new InvalidOperationException(err.GetString());

        // Copy out of the document before yielding so nothing is read after it is disposed.
        string? thinking = null, content = null;
        if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
        {
            if (msg.TryGetProperty("thinking", out var t) && t.ValueKind == JsonValueKind.String) thinking = t.GetString();
            if (msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) content = c.GetString();
        }
        bool done = root.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True;
        int prompt = root.TryGetProperty("prompt_eval_count", out var p) && p.TryGetInt32(out var pi) ? pi : 0;
        int reply = root.TryGetProperty("eval_count", out var e) && e.TryGetInt32(out var ei) ? ei : 0;

        if (!string.IsNullOrEmpty(thinking)) yield return new ThinkingDelta(thinking);
        if (!string.IsNullOrEmpty(content)) yield return new ContentDelta(content);
        if (done) yield return new StreamDone(prompt, reply);
    }

    private static async Task<string> ErrorTextAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } msg) return msg;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* not JSON */ }
        return $"{(int)resp.StatusCode} {resp.ReasonPhrase}";
    }
}
