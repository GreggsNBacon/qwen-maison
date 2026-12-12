using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class ChatLinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"));
    private readonly ChatStore _store;
    private readonly FakeBackend _backend = new();
    private readonly ChatHub _hub;
    private bool _sidebar;

    public ChatLinkTests()
    {
        _store = new ChatStore(Path.Combine(_root, "chats"));
        var env = new ChatEnvironment(
            Model: () => Task.FromResult<(string BaseUrl, string Model, int Ctx)?>(("http://localhost:11434", "test-model", 32768)),
            HasVision: _ => Task.FromResult(false),
            ReadLinks: () => false,
            PoolUrlFor: _ => "http://localhost:11434");
        _hub = new ChatHub(_store, new WaterMeter(Path.Combine(_root, "water.json")), _backend, env);
    }

    public void Dispose()
    {
        _hub.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private sealed class Viewer
    {
        public ChatLink Link = null!;
        public readonly ConcurrentQueue<JsonElement> Got = new();
        public IEnumerable<string> Types => Got.Select(m => m.GetProperty("t").GetString()!);
        public IEnumerable<JsonElement> Of(string t) => Got.Where(m => m.GetProperty("t").GetString() == t);
    }

    private Viewer Connect(Func<byte[], IProgress<double>, Task<string>>? transcribe = null)
    {
        var v = new Viewer();
        v.Link = new ChatLink(_hub, json => v.Got.Enqueue(JsonDocument.Parse(json).RootElement.Clone()),
            () => ChatStatus.Describe(true, false, "", null), transcribe,
            () => _sidebar, open => _sidebar = open,
            () => new ChatTheme("#8B6CFF", "normal"));
        return v;
    }

    private static string Msg(object m) => JsonSerializer.Serialize(m);

    [Fact]
    public async Task Hello_sends_theme_status_list_water_sidebar_in_order()
    {
        _sidebar = true;
        var v = Connect();

        await v.Link.ReceiveAsync(Msg(new { t = "hello" }));

        Assert.Equal(["theme", "status", "list", "water", "sidebar"], v.Types);
        var theme = v.Of("theme").Single();
        Assert.Equal("#8B6CFF", theme.GetProperty("accent").GetString());
        Assert.Equal("normal", theme.GetProperty("textSize").GetString());
        var status = v.Of("status").Single();
        Assert.Equal("Ready · private · on your PC", status.GetProperty("pill").GetString());
        Assert.True(status.GetProperty("ready").GetBoolean());
        Assert.Equal(_hub.WaterText, v.Of("water").Single().GetProperty("text").GetString());
        Assert.Equal(WaterMeter.InfoText, v.Of("water").Single().GetProperty("info").GetString());
        Assert.True(v.Of("sidebar").Single().GetProperty("open").GetBoolean());
    }

    [Fact]
    public async Task Open_then_send_streams_delta_only_for_open_conv()
    {
        var a = _hub.New();
        var b = _hub.New();
        var va = Connect();
        var vb = Connect();
        await va.Link.ReceiveAsync(Msg(new { t = "open", id = a.Id }));
        await vb.Link.ReceiveAsync(Msg(new { t = "open", id = b.Id }));
        Assert.Equal(a.Id, va.Of("conv").Single().GetProperty("conv").GetProperty("id").GetString());

        await va.Link.ReceiveAsync(Msg(new { t = "send", id = a.Id, text = "hi", files = Array.Empty<object>() }));
        await _hub.WhenIdle(a.Id);

        Assert.Equal("Hello", string.Concat(va.Of("delta").Select(d => d.GetProperty("text").GetString())));
        Assert.All(va.Of("delta"), d => Assert.Equal(a.Id, d.GetProperty("id").GetString()));
        Assert.Empty(vb.Of("delta"));
        Assert.Empty(vb.Of("busy"));
        Assert.Empty(vb.Of("note"));
        Assert.Contains("list", va.Types);
        Assert.Contains("list", vb.Types);
        Assert.Contains("water", va.Types);
        Assert.Contains("water", vb.Types);
        Assert.Contains(va.Of("busy"), m => m.GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Malformed_json_is_ignored()
    {
        var v = Connect();
        await v.Link.ReceiveAsync("{\"t\":");
        await v.Link.ReceiveAsync("[1,2]");
        await v.Link.ReceiveAsync("{\"nothing\":true}");
        await v.Link.ReceiveAsync(Msg(new { t = "bogus" }));
        await v.Link.ReceiveAsync(Msg(new { t = "send", id = 5, text = new[] { 1 } }));
        Assert.Empty(v.Got);
    }

    [Fact]
    public void Status_copy_local_pool_and_not_ready()
    {
        Assert.Equal(new ChatStatusInfo("Ready · private · on your PC", "Nothing you type leaves this PC", true, null),
            ChatStatus.Describe(true, false, "Gaming-PC", null));
        Assert.Equal(new ChatStatusInfo("Ready · on Gaming-PC, at home", "Nothing you type leaves your home", true, "Busy GPU"),
            ChatStatus.Describe(true, true, "Gaming-PC", "Busy GPU"));
        Assert.Equal(new ChatStatusInfo("AI isn't running", "Nothing you type leaves this PC", false, null),
            ChatStatus.Describe(false, false, "", null));
    }

    [Fact]
    public async Task Send_refusal_becomes_refused_message()
    {
        var c = _hub.New();
        var v = Connect();
        var files = Enumerable.Range(0, 6).Select(i => new { name = $"f{i}.txt", data = Convert.ToBase64String("x"u8.ToArray()) }).ToArray();

        await v.Link.ReceiveAsync(Msg(new { t = "send", id = c.Id, text = "look", files }));

        var refused = v.Of("refused").Single();
        Assert.Equal("You can attach up to 5 files at a time.", refused.GetProperty("text").GetString());
        Assert.Equal(c.Id, refused.GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_send_that_fails_is_refused_so_the_page_is_not_left_waiting()
    {
        var env = new ChatEnvironment(
            Model: () => throw new InvalidOperationException("the big model engine didn't start"),
            HasVision: _ => Task.FromResult(false),
            ReadLinks: () => false,
            PoolUrlFor: _ => "http://localhost:11434");
        using var hub = new ChatHub(_store, new WaterMeter(Path.Combine(_root, "w2.json")), _backend, env);
        var c = hub.New();
        var got = new ConcurrentQueue<JsonElement>();
        using var link = new ChatLink(hub, j => got.Enqueue(JsonDocument.Parse(j).RootElement.Clone()),
            () => ChatStatus.Describe(true, false, "", null), null, () => false, _ => { }, () => new ChatTheme("#8B6CFF", "normal"));

        await link.ReceiveAsync(Msg(new { t = "send", id = c.Id, text = "hi", files = Array.Empty<object>() }));
        await link.ReceiveAsync(Msg(new { t = "send", id = c.Id, text = "hi", files = new[] { new { name = "a.txt", data = "%%%" } } }));

        var refused = got.Where(m => m.GetProperty("t").GetString() == "refused").Select(m => m.GetProperty("text").GetString()).ToList();
        Assert.Equal(2, refused.Count);
        Assert.Equal("Something went wrong: the big model engine didn't start", refused[0]);
        Assert.StartsWith("Something went wrong: ", refused[1]);
        Assert.False(hub.IsBusy(c.Id));
    }

    [Fact]
    public async Task Send_without_an_id_starts_a_new_conversation_and_opens_it()
    {
        var v = Connect();

        await v.Link.ReceiveAsync(Msg(new { t = "send", text = "hello", files = Array.Empty<object>() }));

        var id = v.Of("conv").First().GetProperty("conv").GetProperty("id").GetString()!;
        await _hub.WhenIdle(id);
        Assert.Equal("Hello", _store.Load(id)!.Messages.Last().Text);
        Assert.Equal("Hello", string.Concat(v.Of("delta").Select(d => d.GetProperty("text").GetString())));
    }

    [Fact]
    public async Task Conv_payload_leaves_out_document_text_and_file_returns_bytes()
    {
        var c = _store.Create();
        var file = _store.SaveAttachment(c.Id, "pic.png", [1, 2, 3]);
        c.Messages.Add(new ChatMessage { Id = "m1", Role = "user", Text = "see", Attachments = [new ChatAttachment { Id = "a1", Name = "pic.png", Kind = "image", File = file, Text = "SECRET-BODY" }] });
        _store.Save(c);
        var v = Connect();

        await v.Link.ReceiveAsync(Msg(new { t = "open", id = c.Id }));
        await v.Link.ReceiveAsync(Msg(new { t = "file", id = c.Id, file }));
        await v.Link.ReceiveAsync(Msg(new { t = "file", id = c.Id, file = "..\\..\\x" }));

        var conv = v.Of("conv").Single();
        Assert.DoesNotContain("SECRET-BODY", conv.GetRawText());
        Assert.Equal("pic.png", conv.GetProperty("conv").GetProperty("messages")[0].GetProperty("attachments")[0].GetProperty("name").GetString());
        var f = v.Of("file").Single();
        Assert.Equal("image/png", f.GetProperty("mime").GetString());
        Assert.Equal(new byte[] { 1, 2, 3 }, Convert.FromBase64String(f.GetProperty("data").GetString()!));
    }

    [Fact]
    public async Task Voice_sends_progress_then_text_and_errors_are_reported()
    {
        var v = Connect(async (wav, progress) => { progress.Report(0.5); await Task.Yield(); return "hello maison"; });
        await v.Link.ReceiveAsync(Msg(new { t = "voice", wav = Convert.ToBase64String([1, 2]) }));
        Assert.Equal("downloading", v.Of("voice").First().GetProperty("state").GetString());
        Assert.Equal("text", v.Of("voice").Last().GetProperty("state").GetString());
        Assert.Equal("hello maison", v.Of("voice").Last().GetProperty("text").GetString());

        var bad = Connect((_, _) => throw new InvalidOperationException("no mic data"));
        await bad.Link.ReceiveAsync(Msg(new { t = "voice", wav = Convert.ToBase64String([1]) }));
        Assert.Equal("error", bad.Of("voice").Single().GetProperty("state").GetString());
        Assert.Equal("no mic data", bad.Of("voice").Single().GetProperty("text").GetString());

        var none = Connect();
        await none.Link.ReceiveAsync(Msg(new { t = "voice", wav = Convert.ToBase64String([1]) }));
        Assert.Equal("error", none.Of("voice").Single().GetProperty("state").GetString());
    }

    [Fact]
    public async Task Disposed_link_sends_nothing_more_and_sidebar_is_stored()
    {
        var v = Connect();
        await v.Link.ReceiveAsync(Msg(new { t = "sidebar", open = true }));
        Assert.True(_sidebar);
        v.Link.Dispose();
        _hub.Rename(_hub.New().Id, "x");
        await v.Link.ReceiveAsync(Msg(new { t = "list" }));
        Assert.Empty(v.Got);
    }
}
