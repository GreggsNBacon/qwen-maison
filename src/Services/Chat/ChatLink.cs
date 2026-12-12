using System.IO;
using System.Text.Json;

namespace Maison.Services.Chat;

/// <summary>Accent colour (CSS, e.g. "#8B6CFF") and reading size ("small", "normal" or "large") the page should use.</summary>
public sealed record ChatTheme(string Accent, string TextSize);

/// <summary>
/// One viewer's end of the chat protocol (a WebView2 page or a portal WebSocket): parses the page's JSON messages, calls the
/// <see cref="ChatHub"/>, and sends hub events back as JSON. Only events for the conversation this viewer has open are
/// forwarded, plus the conversation list and the water total.
/// <para>Page to host: hello, list, open, new, send, stop, retry, rename, delete, voice, sidebar, file.
/// Host to page: theme, status, list, conv, delta, busy, note, water, refused, voice, file, sidebar.</para>
/// </summary>
public sealed class ChatLink : IDisposable
{
    private const long MaxFileBytes = 20L * 1024 * 1024;
    private const int MaxFiles = 5;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public const string TooBigText = "Those files are too big. The limit is 20 MB for each file, and 5 files at a time.";
    public const string NoVoiceText = "Voice input isn't available here.";

    private readonly ChatHub _hub;
    private readonly Action<string> _send;
    private readonly Func<ChatStatusInfo> _status;
    private readonly Func<byte[], IProgress<double>, Task<string>>? _transcribe;
    private readonly Func<bool> _getSidebar;
    private readonly Action<bool> _setSidebar;
    private readonly Func<ChatTheme> _theme;

    /// <summary>Orders everything sent to the viewer, and makes "take a snapshot, send it" atomic against live events.</summary>
    private readonly object _gate = new();
    private string? _open;
    private string? _query;
    private volatile bool _disposed;

    /// <param name="send">Sends one JSON message to the viewer. Must be safe to call from any thread.</param>
    /// <param name="theme">Defaults to the app's accent colour and "normal" text.</param>
    public ChatLink(ChatHub hub, Action<string> send, Func<ChatStatusInfo> status,
        Func<byte[], IProgress<double>, Task<string>>? transcribe, Func<bool> getSidebar, Action<bool> setSidebar,
        Func<ChatTheme>? theme = null)
    {
        _hub = hub;
        _send = send;
        _status = status;
        _transcribe = transcribe;
        _getSidebar = getSidebar;
        _setSidebar = setSidebar;
        _theme = theme ?? DefaultTheme;
        _hub.Event += OnHubEvent;
    }

    /// <summary>The app's current accent colour, with normal-size text.</summary>
    public static ChatTheme DefaultTheme()
    {
        var name = Models.AppConfig.Current.Accent;
        var hex = Theming.Accents.FirstOrDefault(a => a.Name == name).Hex;
        if (string.IsNullOrEmpty(hex))
        {
            var c = Wpf.Ui.Appearance.ApplicationAccentColorManager.SystemAccent;
            hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        return new ChatTheme(hex, "normal");
    }

    public void PushTheme()
    {
        var t = _theme();
        Post(new { t = "theme", accent = t.Accent, textSize = t.TextSize });
    }

    public void PushStatus()
    {
        var s = _status();
        Post(new { t = "status", pill = s.Pill, footer = s.Footer, ready = s.Ready, warning = s.Warning });
    }

    /// <summary>Handles one message from the page. Never throws; anything it can't understand is ignored.</summary>
    public void Receive(string json) => _ = ReceiveAsync(json);

    internal async Task ReceiveAsync(string json)
    {
        if (_disposed) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("t", out var tp) || tp.ValueKind != JsonValueKind.String) return;
            switch (tp.GetString())
            {
                case "hello":
                    PushTheme();
                    PushStatus();
                    PushList();
                    PushWater();
                    Post(new { t = "sidebar", open = _getSidebar() });
                    break;
                case "list":
                    _query = Str(m, "q");
                    PushList();
                    break;
                case "open":
                    if (Str(m, "id") is { Length: > 0 } openId) OpenConversation(openId);
                    break;
                case "new":
                    OpenConversation(_hub.New().Id);
                    break;
                case "send":
                    // The page is waiting with its input cleared, so a failure must be answered, never swallowed.
                    try { await SendAsync(m); }
                    catch (Exception ex) { Post(new { t = "refused", id = Str(m, "id"), text = $"Something went wrong: {ex.Message}" }); }
                    break;
                case "stop":
                    if (Str(m, "id") is { } stopId) _hub.Stop(stopId);
                    break;
                case "retry":
                    if (Str(m, "id") is { } retryId)
                    {
                        try { await _hub.RetryAsync(retryId); }
                        catch (Exception ex) { Post(new { t = "note", id = retryId, text = $"Something went wrong: {ex.Message}", kind = "info" }); }
                    }
                    break;
                case "rename":
                    if (Str(m, "id") is { } renId && Str(m, "title")?.Trim() is { Length: > 0 } title) _hub.Rename(renId, title.Length > 60 ? title[..60] : title);
                    break;
                case "delete":
                    if (Str(m, "id") is { } delId) Delete(delId);
                    break;
                case "voice":
                    await VoiceAsync(Str(m, "wav"));
                    break;
                case "sidebar":
                    if (m.TryGetProperty("open", out var o) && o.ValueKind is JsonValueKind.True or JsonValueKind.False) _setSidebar(o.GetBoolean());
                    break;
                case "file":
                    SendFile(Str(m, "id"), Str(m, "file"));
                    break;
            }
        }
        catch { /* malformed or unexpected message: ignore it */ }
    }

    private async Task SendAsync(JsonElement m)
    {
        if (m.TryGetProperty("id", out var idp) && idp.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return;
        var id = Str(m, "id");
        var text = Str(m, "text") ?? "";
        var files = new List<(string Name, byte[] Data)>();
        if (m.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
        {
            long total = 0;
            foreach (var f in fs.EnumerateArray())
            {
                var b64 = Str(f, "data") ?? "";
                total += (long)b64.Length * 3 / 4;
                if (total > MaxFiles * MaxFileBytes || files.Count >= 64) { Post(new { t = "refused", id, text = TooBigText }); return; }
                files.Add((Str(f, "name") ?? "file", Convert.FromBase64String(b64)));
            }
        }

        if (string.IsNullOrWhiteSpace(text) && files.Count == 0) return;
        if (string.IsNullOrEmpty(id)) id = _hub.New().Id;
        if (_open != id) OpenConversation(id);
        if (await _hub.SendAsync(id, text, files) is SendResult.Refused r)
            Post(new { t = "refused", id, text = r.Reason });
    }

    private void Delete(string id)
    {
        _hub.Delete(id);
        if (_hub.IsBusy(id)) Post(new { t = "refused", id, text = ChatHub.BusyText });
        else lock (_gate) if (_open == id) _open = null;
    }

    private async Task VoiceAsync(string? wavBase64)
    {
        if (_transcribe is null || string.IsNullOrEmpty(wavBase64)) { Post(new { t = "voice", state = "error", text = NoVoiceText }); return; }
        try
        {
            var text = await _transcribe(Convert.FromBase64String(wavBase64), new Sync<double>(p => Post(new { t = "voice", state = "downloading", progress = p })));
            Post(new { t = "voice", state = "text", text });
        }
        catch (Exception ex) { Post(new { t = "voice", state = "error", text = ex.Message }); }
    }

    private void SendFile(string? id, string? file)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(file) || _hub.ReadAttachment(id, file) is not { } bytes) return;
        Post(new { t = "file", id, file, mime = MimeOf(file), data = Convert.ToBase64String(bytes) });
    }

    private static string MimeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream",
    };

    /// <summary>Starts following a conversation and sends its current state. Takes the snapshot under the gate so no live event slips between.</summary>
    private void OpenConversation(string id)
    {
        lock (_gate)
        {
            _open = id;
            SendConv(id);
        }
    }

    private void SendConv(string id)
    {
        if (_hub.Get(id) is not { } c) { Post(new { t = "refused", id, text = ChatHub.DeletedText }); return; }
        var conv = new
        {
            c.Id,
            c.Title,
            Messages = c.Messages.Select(x => new
            {
                x.Id, x.Role, x.Text, x.Thinking, x.Stopped, x.Error, x.Created,
                // The extracted text of documents and pages stays on the PC; the page only needs names and thumbnails.
                Attachments = x.Attachments.Select(a => new { a.Id, a.Name, a.Kind, a.File, a.Pages, a.Url, a.Note }),
            }),
        };
        Post(new { t = "conv", conv, busy = _hub.IsBusy(id) });
    }

    private void PushList()
    {
        var items = _hub.List(_query).Select(s => new { s.Id, s.Title, Updated = s.Updated });
        Post(new { t = "list", items });
    }

    private void PushWater() => Post(new { t = "water", text = _hub.WaterText, info = WaterMeter.InfoText });

    private void OnHubEvent(HubEvent e)
    {
        if (_disposed) return;
        try
        {
            switch (e)
            {
                case HubEvent.ListChanged:
                    PushList();
                    break;
                case HubEvent.Water w:
                    Post(new { t = "water", text = w.TotalText, info = WaterMeter.InfoText });
                    break;
                case HubEvent.ConversationChanged cc:
                    lock (_gate) if (_open == cc.Id) SendConv(cc.Id);
                    break;
                case HubEvent.Delta d:
                    lock (_gate)
                        if (_open == d.ConvId)
                            Post(new { t = "delta", id = d.ConvId, msgId = d.MsgId, text = d.Text, thinking = d.Thinking, offset = d.Offset, thinkingOffset = d.ThinkingOffset });
                    break;
                case HubEvent.Busy b:
                    lock (_gate) if (_open == b.ConvId) Post(new { t = "busy", id = b.ConvId, on = b.On });
                    break;
                case HubEvent.Note n:
                    lock (_gate) if (_open == n.ConvId) Post(new { t = "note", id = n.ConvId, text = n.Text, kind = n.Kind });
                    break;
            }
        }
        catch { /* a viewer that can't be reached must not stop the reply */ }
    }

    private void Post(object message)
    {
        if (_disposed) return;
        var json = JsonSerializer.Serialize(message, Json);
        lock (_gate) _send(json);
    }

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Progress that reports on the calling thread, in order (unlike <see cref="Progress{T}"/>).</summary>
    private sealed class Sync<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hub.Event -= OnHubEvent;
    }
}
