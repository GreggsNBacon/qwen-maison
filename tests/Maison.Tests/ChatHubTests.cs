using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using Maison.Services.Chat;

namespace Maison.Tests;

/// <summary>Scripted chat backend: yields <see cref="Events"/>, then optionally waits on <see cref="Gate"/>, then optionally throws.</summary>
internal sealed class FakeBackend : IChatBackend
{
    public List<StreamEvent> Events { get; set; } = [new ContentDelta("Hel"), new ContentDelta("lo"), new StreamDone(10, 2)];
    public TaskCompletionSource? Gate { get; set; }
    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? Throw { get; set; }
    public Exception? CompleteThrows { get; set; }
    public string CompleteResult { get; set; } = "A title";
    public ConcurrentQueue<IReadOnlyList<BackendMessage>> Received { get; } = new();

    public async IAsyncEnumerable<StreamEvent> StreamAsync(string baseUrl, string model, IReadOnlyList<BackendMessage> messages,
        [EnumeratorCancellation] CancellationToken ct)
    {
        Received.Enqueue(messages);
        foreach (var ev in Events.ToList())
        {
            await Task.Yield();
            yield return ev;
        }
        Reached.TrySetResult();
        if (Gate is { } gate) await gate.Task.WaitAsync(ct);
        if (Throw is { } ex) throw ex;
    }

    public Task<string> CompleteAsync(string baseUrl, string model, string prompt, CancellationToken ct) =>
        CompleteThrows is { } ex ? Task.FromException<string>(ex) : Task.FromResult(CompleteResult);
}

public sealed class ChatHubTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"));
    private readonly ChatStore _store;
    private readonly FakeBackend _backend = new();
    private readonly ConcurrentQueue<HubEvent> _events = new();
    private bool _vision;
    private int _ctx = 32768;
    private WaterMeter _water;
    private ChatHub _hub;

    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static readonly IReadOnlyList<(string Name, byte[] Data)> NoFiles = [];

    public ChatHubTests()
    {
        _store = new ChatStore(Path.Combine(_root, "chats"));
        _water = new WaterMeter(Path.Combine(_root, "water.json"));
        _hub = MakeHub(subscribe: true);
    }

    private ChatHub MakeHub(bool subscribe)
    {
        var env = new ChatEnvironment(
            Model: () => Task.FromResult<(string BaseUrl, string Model, int Ctx)?>(("http://localhost:11434", "test-model", _ctx)),
            HasVision: _ => Task.FromResult(_vision),
            ReadLinks: () => false,
            PoolUrlFor: _ => "http://localhost:11434");
        var hub = new ChatHub(_store, _water, _backend, env);
        if (subscribe) hub.Event += e => _events.Enqueue(e);
        return hub;
    }

    public void Dispose()
    {
        _hub.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private async Task<Conversation> SendAndWait(string text)
    {
        var c = _hub.New();
        Assert.IsType<SendResult.Ok>(await _hub.SendAsync(c.Id, text, NoFiles));
        await _hub.WhenIdle(c.Id);
        return _store.Load(c.Id)!;
    }

    [Fact]
    public async Task Send_streams_saves_and_counts_water()
    {
        var saved = await SendAndWait("Hi there");

        var reply = saved.Messages.Last();
        Assert.Equal("assistant", reply.Role);
        Assert.Equal("Hello", reply.Text);
        Assert.Equal("Hi there", saved.Messages[0].Text);
        Assert.Equal("Hello", string.Concat(_events.OfType<HubEvent.Delta>().Select(d => d.Text)));
        Assert.Equal(1, _water.Replies);
        Assert.Contains(_events, e => e is HubEvent.Water w && w.TotalText == _water.TotalText());
        Assert.False(_hub.IsBusy(saved.Id));
        var sent = _backend.Received.Single();
        Assert.Equal("system", sent[0].Role);
        Assert.Equal(_hub.SystemPrompt, sent[0].Content);
        Assert.Equal("Hi there", sent[^1].Content);
    }

    [Fact]
    public async Task Second_send_while_busy_is_refused_with_copy()
    {
        _backend.Gate = new TaskCompletionSource();
        var c = _hub.New();
        Assert.IsType<SendResult.Ok>(await _hub.SendAsync(c.Id, "one", NoFiles));
        Assert.True(_hub.IsBusy(c.Id));

        var second = await _hub.SendAsync(c.Id, "two", NoFiles);

        Assert.Equal(new SendResult.Refused("Still answering… wait or press Stop."), second);
        _backend.Gate.SetResult();
        await _hub.WhenIdle(c.Id);
        Assert.Equal(2, _store.Load(c.Id)!.Messages.Count);
    }

    [Fact]
    public async Task Stop_keeps_partial_text_and_marks_stopped()
    {
        _backend.Events = [new ContentDelta("Par"), new ContentDelta("tial")];
        _backend.Gate = new TaskCompletionSource();
        var c = _hub.New();
        await _hub.SendAsync(c.Id, "tell me", NoFiles);
        await _backend.Reached.Task;

        _hub.Stop(c.Id);
        await _hub.WhenIdle(c.Id);

        var reply = _store.Load(c.Id)!.Messages.Last();
        Assert.Equal("Partial", reply.Text);
        Assert.True(reply.Stopped);
        Assert.Null(reply.Error);
        Assert.False(_hub.IsBusy(c.Id));
        Assert.Equal(0, _water.Replies);
    }

    [Fact]
    public async Task Backend_error_keeps_user_message_and_raises_error_note()
    {
        _backend.Events = [];
        _backend.Throw = new InvalidOperationException("model crashed");
        var c = _hub.New();
        await _hub.SendAsync(c.Id, "hello?", NoFiles);
        await _hub.WhenIdle(c.Id);

        var saved = _store.Load(c.Id)!;
        Assert.Equal("hello?", saved.Messages[0].Text);
        Assert.Equal("model crashed", saved.Messages.Last().Error);
        Assert.Contains(_events, e => e is HubEvent.Note { Kind: "error" } n
            && n.Text == "Something went wrong: model crashed. Your message is saved; press ↻ to try again.");

        _backend.Throw = null;
        _backend.Events = [new ContentDelta("Fine now"), new StreamDone(1, 1)];
        await _hub.RetryAsync(c.Id);
        await _hub.WhenIdle(c.Id);

        saved = _store.Load(c.Id)!;
        Assert.Equal(2, saved.Messages.Count);
        Assert.Equal("Fine now", saved.Messages[1].Text);
        Assert.Null(saved.Messages[1].Error);
        Assert.Equal("hello?", _backend.Received.Last()[^1].Content);
    }

    [Fact]
    public async Task Generation_continues_with_no_subscribers()
    {
        _hub.Dispose();
        _hub = MakeHub(subscribe: false);

        var saved = await SendAndWait("anyone there?");

        Assert.Equal("Hello", saved.Messages.Last().Text);
        Assert.Equal(1, _water.Replies);
    }

    [Fact]
    public async Task Trim_note_added_once()
    {
        _ctx = 4096;
        var c = _store.Create();
        for (var i = 0; i < 20; i++)
            c.Messages.Add(new ChatMessage { Id = Guid.NewGuid().ToString("N"), Role = i % 2 == 0 ? "user" : "assistant", Text = new string('x', 2000) });
        _store.Save(c);

        Assert.IsType<SendResult.Ok>(await _hub.SendAsync(c.Id, "first", NoFiles));
        await _hub.WhenIdle(c.Id);
        Assert.IsType<SendResult.Ok>(await _hub.SendAsync(c.Id, "second", NoFiles));
        await _hub.WhenIdle(c.Id);

        const string trim = "I can't remember the start of this chat anymore. Start a new chat for a fresh topic.";
        var saved = _store.Load(c.Id)!;
        Assert.Single(saved.Messages, m => m.Role == "note" && m.Text == trim);
        Assert.True(saved.TrimNoted);
        Assert.Single(_events, e => e is HubEvent.Note { Kind: "trim" });
    }

    [Fact]
    public async Task Glass_nudge_raised_on_crossing()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "water.json"), "{\"replies\":124}");
        _water = new WaterMeter(Path.Combine(_root, "water.json"));
        _hub.Dispose();
        _hub = MakeHub(subscribe: true);

        var saved = await SendAndWait("one more");

        Assert.Equal(125, _water.Replies);
        Assert.Contains(_events, e => e is HubEvent.Note { Kind: "water" } n && n.Text == WaterMeter.NudgeText);
        Assert.DoesNotContain(saved.Messages, m => m.Text == WaterMeter.NudgeText);
    }

    [Fact]
    public async Task Image_on_non_vision_model_refused_with_copy()
    {
        _vision = false;
        var c = _hub.New();

        var result = await _hub.SendAsync(c.Id, "what is this?", [("p.png", TinyPng)]);

        Assert.Equal(new SendResult.Refused("test-model can't look at pictures. Pick a model with vision in Advanced → Models."), result);
        Assert.False(_hub.IsBusy(c.Id));
        Assert.Null(_store.Load(c.Id));
        Assert.Empty(_backend.Received);
    }

    [Fact]
    public async Task Title_generated_after_first_reply_with_fallback()
    {
        _backend.CompleteThrows = new InvalidOperationException("no");

        var saved = await SendAndWait("Please help me plan a trip to Lisbon next spring");

        Assert.Equal("Please help me plan a trip", saved.Title);
        Assert.Contains(_events, e => e is HubEvent.ListChanged);
    }

    [Fact]
    public async Task Slow_model_is_not_asked_for_a_title()
    {
        _backend.CompleteResult = "Made by the model";
        _hub.Dispose();
        _hub = new ChatHub(_store, _water, _backend, new ChatEnvironment(
            Model: () => Task.FromResult<(string BaseUrl, string Model, int Ctx)?>(("http://localhost:1", "big-model", _ctx)),
            HasVision: _ => Task.FromResult(false),
            ReadLinks: () => false,
            PoolUrlFor: _ => "http://localhost:1")
        { ModelTitle = model => model != "big-model" });

        var saved = await SendAndWait("Please help me plan a trip to Lisbon next spring");

        Assert.Equal("Please help me plan a trip", saved.Title);
    }

    [Fact]
    public async Task Delete_while_busy_refused()
    {
        _backend.Gate = new TaskCompletionSource();
        var c = _hub.New();
        await _hub.SendAsync(c.Id, "busy", NoFiles);

        _hub.Delete(c.Id);

        Assert.NotNull(_store.Load(c.Id));
        _backend.Gate.SetResult();
        await _hub.WhenIdle(c.Id);
        _hub.Delete(c.Id);
        Assert.Null(_store.Load(c.Id));
    }
}
