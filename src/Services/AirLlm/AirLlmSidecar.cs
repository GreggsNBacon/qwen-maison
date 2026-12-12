using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using Maison.Models;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Maison.Services.Chat;

namespace Maison.Services.AirLlm;

/// <summary>
/// The Python process that runs a big model. It speaks Ollama's chat format on 127.0.0.1, so the chat's normal backend talks
/// to it. Started when a chat first needs it; it stops itself after an idle spell and when maison exits.
/// </summary>
public static class AirLlmSidecar
{
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static Process? _proc;
    private static int _port;
    private static readonly StringBuilder Tail = new();

    /// <summary>Self-test: use this Python (with --stub) instead of the private environment.</summary>
    public static string? StubPython => Environment.GetEnvironmentVariable("MAISON_AIRLLM_PYTHON") is { Length: > 0 } p ? p : null;

    public static string? BaseUrl { get { lock (Gate) return _proc is { HasExited: false } ? $"http://127.0.0.1:{_port}" : null; } }

    /// <summary>The last lines the process printed (for error messages).</summary>
    public static string LogTail { get { lock (Gate) return Tail.ToString(); } }

    public static async Task<string> EnsureStartedAsync(CancellationToken ct = default)
    {
        await StartLock.WaitAsync(ct);
        try
        {
            if (BaseUrl is { } url) return url;
            var cfg = AppConfig.Current;
            var python = StubPython ?? AirLlm.PythonExe;
            if (!File.Exists(python)) throw new InvalidOperationException("Big models aren't installed. Turn them on in Settings.");
            AirLlm.ExtractSidecar();

            int port = FreePort();
            var psi = new ProcessStartInfo(python)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AirLlm.Root,
            };
            foreach (var a in new[] { AirLlm.SidecarPy, "--port", port.ToString(), "--idle", cfg.AirLlmIdleMinutes.ToString(),
                         "--max-seq-len", Math.Max(512, cfg.AirLlmContext).ToString() })
                psi.ArgumentList.Add(a);
            if (cfg.AirLlmCompression is "4bit" or "8bit") { psi.ArgumentList.Add("--compression"); psi.ArgumentList.Add(cfg.AirLlmCompression); }
            if (StubPython is not null) psi.ArgumentList.Add("--stub");
            foreach (var kv in AirLlm.Env()) psi.Environment[kv.Key] = kv.Value;

            lock (Gate) Tail.Clear();
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            DataReceivedEventHandler onLine = (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (Gate)
                {
                    Tail.AppendLine(e.Data);
                    if (Tail.Length > 4000) Tail.Remove(0, Tail.Length - 3000);
                }
            };
            p.OutputDataReceived += onLine;
            p.ErrorDataReceived += onLine;
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            lock (Gate) { _proc = p; _port = port; }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            for (int i = 0; i < 120; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (p.HasExited) throw new InvalidOperationException("The big-model engine stopped at start-up:\n" + LogTail);
                try { using var r = await http.GetAsync($"http://127.0.0.1:{port}/maison/status", ct); if (r.IsSuccessStatusCode) return $"http://127.0.0.1:{port}"; }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
                await Task.Delay(500, ct);
            }
            Stop();
            throw new InvalidOperationException("The big-model engine didn't start in time.");
        }
        finally { StartLock.Release(); }
    }

    public static void Stop()
    {
        Process? p;
        lock (Gate) { p = _proc; _proc = null; }
        try { if (p is { HasExited: false }) p.Kill(true); } catch { }
        p?.Dispose();
    }

    /// <summary>"idle", "loading", "ready" or "error" with a plain message, or null when the engine isn't running.</summary>
    public static async Task<(string State, string Message)?> StatusAsync(CancellationToken ct = default)
    {
        if (BaseUrl is not { } url) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var j = await http.GetFromJsonAsync<JsonElement>(url + "/maison/status", ct);
            return (j.GetProperty("state").GetString() ?? "", j.GetProperty("message").GetString() ?? "");
        }
        catch { return null; }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}

/// <summary>
/// Makes Chat use the picked big model when big models are on. Everything else about the chat is unchanged:
/// <see cref="ChatHub"/> still gets its model from <c>Model</c>, its stream URL from <c>PoolUrlFor</c>.
/// </summary>
public static class AirLlmRouting
{
    public static ChatEnvironment Wrap(ChatEnvironment inner) => inner with
    {
        Model = async () =>
        {
            if (!AirLlm.ChatActive) return await inner.Model();
            var url = await AirLlmSidecar.EnsureStartedAsync();
            return (url, AppConfig.Current.AirLlmActiveModel, Math.Max(512, AppConfig.Current.AirLlmContext));
        },
        HasVision = model => IsBig(model) ? Task.FromResult(false) : inner.HasVision(model),
        PoolUrlFor = id => AirLlm.ChatActive && AirLlmSidecar.BaseUrl is { } u ? u : inner.PoolUrlFor(id),
        // A title costs a big model minutes, and the next message would wait behind it.
        ModelTitle = model => !IsBig(model) && inner.ModelTitle(model),
    };

    private static bool IsBig(string model) =>
        AirLlm.ChatActive && string.Equals(model, AppConfig.Current.AirLlmActiveModel, StringComparison.OrdinalIgnoreCase);
}
