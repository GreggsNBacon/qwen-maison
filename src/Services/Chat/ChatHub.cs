using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace Maison.Services.Chat;

/// <summary>
/// What the hub needs from the rest of the app. <see cref="Model"/> gives the main model and its context size (null when the
/// AI engine isn't ready); <see cref="PoolUrlFor"/> maps a conversation id to the base URL its replies stream from (the plain
/// Ollama URL when the AI pool is off).
/// </summary>
public sealed record ChatEnvironment(
    Func<Task<(string BaseUrl, string Model, int Ctx)?>> Model,
    Func<string, Task<bool>> HasVision,
    Func<bool> ReadLinks,
    Func<string, string> PoolUrlFor)
{
    /// <summary>Whether this model is asked to write the chat's title. Models too slow for that get the first words of the message.</summary>
    public Func<string, bool> ModelTitle { get; init; } = _ => true;
}

/// <summary>Something viewers of the chat should show. Raised on background threads.</summary>
public abstract record HubEvent
{
    public sealed record ListChanged : HubEvent;
    public sealed record ConversationChanged(string Id) : HubEvent;
    /// <summary>New reply text and/or thinking since the previous Delta for that message.</summary>
    public sealed record Delta(string ConvId, string MsgId, string? Text, string? Thinking) : HubEvent
    {
        /// <summary>Where <see cref="Text"/> starts in the reply, in characters. Lets a viewer that also holds a snapshot skip what it already has.</summary>
        public int Offset { get; init; }
        /// <summary>Where <see cref="Thinking"/> starts in the reply's thinking text.</summary>
        public int ThinkingOffset { get; init; }
    }
    public sealed record Busy(string ConvId, bool On) : HubEvent;
    /// <summary><see cref="Kind"/> is "trim", "doc", "water", "error" or "info".</summary>
    public sealed record Note(string ConvId, string Text, string Kind) : HubEvent;
    public sealed record Water(string TotalText) : HubEvent;
}

/// <summary>Outcome of <see cref="ChatHub.SendAsync"/>: generation started, or a plain-language reason it didn't.</summary>
public abstract record SendResult
{
    public sealed record Ok : SendResult;
    public sealed record Refused(string Reason) : SendResult;
}

/// <summary>
/// Owns every conversation and its in-progress reply, like <see cref="TerminalHub"/> owns terminals. Replies generate on
/// background tasks whether or not anyone is watching; viewers follow along through <see cref="Event"/>.
/// </summary>
public sealed class ChatHub(ChatStore store, WaterMeter water, IChatBackend backend, ChatEnvironment env) : IDisposable
{
    public const string BusyText = "Still answering… wait or press Stop.";
    public const string TooManyFilesText = "You can attach up to 5 files at a time.";
    public const string NotRunningText = "The AI engine isn't running. Open Advanced → Dashboard and press Start.";
    public const string DeletedText = "This chat was deleted.";
    public const string TrimText = "I can't remember the start of this chat anymore. Start a new chat for a fresh topic.";
    private const int MaxFiles = 5;
    private static readonly TimeSpan DeltaEvery = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LinkTimeout = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Per-conversation state. Every field is read and written under <see cref="Lock"/>; nothing awaits while holding it.</summary>
    private sealed class Live
    {
        public readonly object Lock = new();
        public Conversation? Conv;
        public bool Busy;
        public bool Deleted;
        public CancellationTokenSource? Cts;
        public Task Run = Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<string, Live> _live = new();
    private readonly object _waterLock = new();
    private readonly CancellationTokenSource _shutdown = new();

    public event Action<HubEvent>? Event;

    public string SystemPrompt { get; } =
        "You are a friendly, helpful assistant running privately on the user's own computer. " +
        "Use plain, everyday language and keep answers clear and to the point. " +
        "If a request is unclear, ask a short question before answering. " +
        "If you don't know something or aren't sure, say so honestly instead of guessing. " +
        "Always answer in the language the user writes in.";

    public string WaterText { get { lock (_waterLock) return water.TotalText(); } }

    public bool IsBusy(string convId) => _live.TryGetValue(convId, out var l) && Locked(l, () => l.Busy);

    /// <summary>Completes when the conversation's current generation (and title) has finished. For tests and shutdown.</summary>
    internal Task WhenIdle(string convId) => _live.TryGetValue(convId, out var l) ? Locked(l, () => l.Run) : Task.CompletedTask;

    /// <summary>A new, empty conversation. It is saved with its first message.</summary>
    public Conversation New()
    {
        var c = store.Create();
        var live = new Live { Conv = c };
        _live[c.Id] = live;
        return Locked(live, () => Clone(c));
    }

    /// <summary>A copy of the conversation including any reply still being written, or null if it doesn't exist.</summary>
    public Conversation? Get(string id)
    {
        if (_live.TryGetValue(id, out var l)) return Locked(l, () => l.Conv is { } c ? Clone(c) : null);
        return store.Load(id);
    }

    public IReadOnlyList<ConversationSummary> List(string? q) => store.List(q);

    /// <summary>The bytes of a file stored with a conversation (an image shown as a thumbnail), or null.</summary>
    public byte[]? ReadAttachment(string convId, string file) => store.ReadAttachment(convId, file);

    public void Rename(string id, string title)
    {
        var live = LiveFor(id);
        lock (live.Lock)
        {
            if (Current(live, id) is not { } c) return;
            c.Title = title;
            store.Save(c);
        }
        Raise(new HubEvent.ConversationChanged(id));
        Raise(new HubEvent.ListChanged());
    }

    /// <summary>Deletes the conversation and its files. Does nothing while a reply is being written.</summary>
    public void Delete(string id)
    {
        var live = LiveFor(id);
        lock (live.Lock)
        {
            if (live.Busy) return;
            live.Deleted = true;
            live.Conv = null;
            store.Delete(id);
        }
        _live.TryRemove(new KeyValuePair<string, Live>(id, live));
        Raise(new HubEvent.ListChanged());
    }

    /// <summary>
    /// Saves the user's message and starts the reply in the background, returning as soon as it has started.
    /// Nothing is saved when the message is refused.
    /// </summary>
    public async Task<SendResult> SendAsync(string convId, string text, IReadOnlyList<(string Name, byte[] Data)> files)
    {
        var live = LiveFor(convId);
        lock (live.Lock)
        {
            if (live.Busy) return new SendResult.Refused(BusyText);
            if (Current(live, convId) == null) return new SendResult.Refused(DeletedText);
            live.Busy = true;
        }

        var started = false;
        try
        {
            if (files.Count > MaxFiles) return new SendResult.Refused(TooManyFilesText);
            if (await env.Model() is not { } m) return new SendResult.Refused(NotRunningText);

            var reads = files.Count == 0 ? [] : await RunSta(() => files.Select(f => (f.Name, f.Data, Read: DocumentReader.Read(f.Name, f.Data))).ToList());
            if (reads.Any(r => r.Read.Problem == null && r.Read.Kind == "image") && !await env.HasVision(m.Model))
                return new SendResult.Refused($"{m.Model} can't look at pictures. Pick a model with vision in Advanced → Models.");

            var user = new ChatMessage { Id = NewId(), Role = "user", Text = text, Tokens = ContextFitter.Estimate(text), Created = DateTime.UtcNow };
            var notes = new List<(string Text, string Kind, bool Save)>();
            foreach (var (name, data, read) in reads)
            {
                if (read.Problem != null) { notes.Add((read.Problem, "doc", true)); continue; }
                var image = read.Kind == "image";
                user.Attachments.Add(new ChatAttachment
                {
                    Id = NewId(),
                    Name = name,
                    Kind = image ? "image" : "document",
                    File = store.SaveAttachment(convId, name, image ? read.ImageBytes! : data),
                    Text = read.Text,
                    Pages = read.Pages,
                    Tokens = image ? ContextFitter.ImageTokens : ContextFitter.Estimate(read.Text ?? ""),
                });
            }
            if (env.ReadLinks())
                foreach (var url in WebText.FindLinks(text))
                {
                    var (link, problem) = await ReadLinkAsync(url);
                    if (link != null) user.Attachments.Add(link);
                    else notes.Add((problem!, "info", false));
                }

            // Fit before anything is saved: a message too big to send is refused and leaves the conversation untouched.
            Conversation conv;
            FitResult fit;
            lock (live.Lock)
            {
                if (live.Deleted || live.Conv == null) return new SendResult.Refused(DeletedText);
                conv = live.Conv;
                conv.Messages.Add(user);
                fit = Fit(conv, m.Ctx);
                if (fit.TooLarge)
                {
                    conv.Messages.Remove(user);
                    return new SendResult.Refused(fit.Notes[0]);
                }
            }
            notes.AddRange(fit.Notes.Select(n => (n, "doc", true)));
            StartReply(live, conv, fit, m.Model, notes);
            started = true;
            return new SendResult.Ok();
        }
        finally
        {
            if (!started) lock (live.Lock) live.Busy = false;
        }
    }

    /// <summary>Stops the reply being written; its text so far is kept and marked stopped. Safe to call at any time.</summary>
    public void Stop(string convId)
    {
        if (!_live.TryGetValue(convId, out var l)) return;
        var cts = Locked(l, () => l.Cts);
        cts?.Cancel(); // outside the lock: cancellation callbacks may run inline
    }

    /// <summary>Writes the reply to the last user message again, replacing a reply that failed.</summary>
    public async Task RetryAsync(string convId)
    {
        var live = LiveFor(convId);
        lock (live.Lock)
        {
            if (live.Busy || Current(live, convId) is not { } c) return;
            var lastUser = c.Messages.FindLastIndex(x => x.Role == "user");
            if (lastUser < 0 || c.Messages.Skip(lastUser + 1).Any(x => x.Role == "assistant" && x.Error == null)) return;
            live.Busy = true;
        }

        var started = false;
        try
        {
            if (await env.Model() is not { } m) { Raise(new HubEvent.Note(convId, NotRunningText, "error")); return; }
            Conversation conv;
            FitResult fit;
            lock (live.Lock)
            {
                if (live.Deleted || live.Conv == null) return;
                conv = live.Conv;
                fit = Fit(conv, m.Ctx);
                if (!fit.TooLarge)
                {
                    var lastUser = conv.Messages.FindLastIndex(x => x.Role == "user");
                    var failed = conv.Messages.Skip(lastUser + 1).Where(x => x.Role == "assistant").ToList();
                    conv.Messages.RemoveAll(failed.Contains);
                }
            }
            if (fit.TooLarge) { Raise(new HubEvent.Note(convId, fit.Notes[0], "doc")); return; }
            // The original send already showed and saved the fit's document notes.
            StartReply(live, conv, fit, m.Model, []);
            started = true;
        }
        finally
        {
            if (!started) lock (live.Lock) live.Busy = false;
        }
    }

    /// <summary>Stops every reply (each is saved as stopped) and waits briefly for them to finish. Call on app exit.</summary>
    public void Dispose()
    {
        _shutdown.Cancel();
        var runs = new List<Task>();
        foreach (var l in _live.Values)
        {
            var (cts, run) = Locked(l, () => (l.Cts, l.Run));
            cts?.Cancel();
            runs.Add(run);
        }
        try { Task.WaitAll(runs.ToArray(), TimeSpan.FromSeconds(3)); } catch { }
    }

    /// <summary>Adds notes and an empty reply, saves, announces, and starts generating. Caller holds Busy.</summary>
    private void StartReply(Live live, Conversation conv, FitResult fit, string model, List<(string Text, string Kind, bool Save)> notes)
    {
        var reply = new ChatMessage { Id = NewId(), Role = "assistant", Created = DateTime.UtcNow };
        var cts = new CancellationTokenSource();
        lock (live.Lock)
        {
            if (fit.OlderDropped && !conv.TrimNoted)
            {
                conv.TrimNoted = true;
                notes.Add((TrimText, "trim", true));
            }
            foreach (var n in notes.Where(n => n.Save))
                conv.Messages.Add(new ChatMessage { Id = NewId(), Role = "note", Text = n.Text, Created = DateTime.UtcNow });
            conv.Messages.Add(reply);
            conv.Updated = DateTime.UtcNow;
            store.Save(conv);
            live.Cts = cts; // set before announcing so a Stop pressed right away still lands
        }

        Raise(new HubEvent.ConversationChanged(conv.Id));
        Raise(new HubEvent.ListChanged());
        foreach (var n in notes) Raise(new HubEvent.Note(conv.Id, n.Text, n.Kind));
        Raise(new HubEvent.Busy(conv.Id, true));

        lock (live.Lock) live.Run = Task.Run(() => GenerateAsync(live, conv, reply, fit, model, cts.Token));
    }

    private async Task GenerateAsync(Live live, Conversation conv, ChatMessage reply, FitResult fit, string model, CancellationToken ct)
    {
        var id = conv.Id;
        var pendingText = new StringBuilder();
        var pendingThinking = new StringBuilder();
        var sinceDelta = new Stopwatch(); // not running until the first Delta, so that one goes out at once
        var sinceSave = Stopwatch.StartNew();
        int textSent = 0, thinkingSent = 0;
        bool stopped = false;
        string? error = null;

        void Flush()
        {
            if (pendingText.Length == 0 && pendingThinking.Length == 0) return;
            Raise(new HubEvent.Delta(id, reply.Id, pendingText.Length > 0 ? pendingText.ToString() : null,
                pendingThinking.Length > 0 ? pendingThinking.ToString() : null) { Offset = textSent, ThinkingOffset = thinkingSent });
            textSent += pendingText.Length;
            thinkingSent += pendingThinking.Length;
            pendingText.Clear();
            pendingThinking.Clear();
            sinceDelta.Restart();
        }

        try
        {
            var messages = new List<BackendMessage> { new("system", SystemPrompt, []) };
            messages.AddRange(fit.Messages.Select(f => new BackendMessage(f.Role, f.Content,
                f.ImageFiles.Select(file => store.ReadAttachment(id, file)).OfType<byte[]>().ToList())));

            await foreach (var ev in backend.StreamAsync(env.PoolUrlFor(id), model, messages, ct).WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                lock (live.Lock)
                {
                    switch (ev)
                    {
                        case ContentDelta d: reply.Text += d.Text; break;
                        case ThinkingDelta t: reply.Thinking += t.Text; break;
                        case StreamDone done: reply.Tokens = done.ReplyTokens; break;
                    }
                    if (sinceSave.Elapsed >= SaveEvery) { store.Save(conv); sinceSave.Restart(); }
                }
                if (ev is ContentDelta cd) pendingText.Append(cd.Text);
                if (ev is ThinkingDelta td) pendingThinking.Append(td.Text);
                if (!sinceDelta.IsRunning || sinceDelta.Elapsed >= DeltaEvery) Flush();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { stopped = true; }
        catch (Exception ex) { error = ex.Message; }
        Flush();

        lock (live.Lock)
        {
            if (stopped) reply.Stopped = true;
            if (error != null) reply.Error = error;
            if (reply.Tokens == 0) reply.Tokens = ContextFitter.Estimate(reply.Text);
            conv.Updated = DateTime.UtcNow;
            store.Save(conv);
            live.Cts = null;
            live.Busy = false;
        }
        Raise(new HubEvent.ConversationChanged(id));
        Raise(new HubEvent.Busy(id, false));

        if (error != null)
        {
            Raise(new HubEvent.Note(id, $"Something went wrong: {error}. Your message is saved; press ↻ to try again.", "error"));
            return;
        }
        if (stopped) return;

        bool crossed;
        string total;
        lock (_waterLock)
        {
            crossed = water.AddReply();
            total = water.TotalText();
        }
        Raise(new HubEvent.Water(total));
        if (crossed) Raise(new HubEvent.Note(id, WaterMeter.NudgeText, "water"));

        await TitleAsync(live, conv, reply, model);
    }

    /// <summary>After the first completed reply in a chat still called "New chat", asks the model for a short title.</summary>
    private async Task TitleAsync(Live live, Conversation conv, ChatMessage reply, string model)
    {
        string first;
        lock (live.Lock)
        {
            if (conv.Title != "New chat" || conv.Messages.Any(x => x != reply && x.Role == "assistant" && x.Error == null && !x.Stopped)) return;
            first = conv.Messages.FirstOrDefault(x => x.Role == "user")?.Text ?? "";
        }

        var title = "";
        if (env.ModelTitle(model))
        try
        {
            var prompt = $"Write a short title (3 to 6 words, no quotes) for a chat that starts with: {(first.Length > 300 ? first[..300] : first)}";
            var answer = await backend.CompleteAsync(env.PoolUrlFor(conv.Id), model, prompt, _shutdown.Token);
            title = answer.Trim().Split('\n')[0].Trim();
        }
        catch { /* the first words will do */ }
        if (title.Length == 0) title = string.Join(' ', first.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(6));
        if (title.Length > 60) title = title[..60].TrimEnd();
        if (title.Length == 0) return;

        lock (live.Lock)
        {
            if (live.Deleted || conv.Title != "New chat") return;
            conv.Title = title;
            store.Save(conv);
        }
        Raise(new HubEvent.ListChanged());
    }

    /// <summary>Fits the conversation up to its last user message (later notes and failed replies are left out).</summary>
    private FitResult Fit(Conversation conv, int ctx)
    {
        var lastUser = conv.Messages.FindLastIndex(x => x.Role == "user");
        var view = new Conversation { Id = conv.Id, Messages = conv.Messages.Take(lastUser + 1).ToList() };
        return ContextFitter.Fit(view, SystemPrompt, ctx);
    }

    private static async Task<(ChatAttachment? Link, string? Problem)> ReadLinkAsync(Uri url)
    {
        using var cts = new CancellationTokenSource(LinkTimeout);
        try
        {
            var text = await WebText.FetchTextAsync(url, cts.Token);
            return (new ChatAttachment
            {
                Id = NewId(),
                Name = url.Host + url.AbsolutePath.TrimEnd('/'),
                Kind = "link",
                Url = url.ToString(),
                Text = text,
                Tokens = ContextFitter.Estimate(text),
            }, null);
        }
        catch (OperationCanceledException) { return (null, $"Couldn't read {url.Host}: it took too long to answer"); }
        catch (Exception ex) { return (null, $"Couldn't read {url.Host}: {ex.Message}"); }
    }

    /// <summary>Runs work on its own STA thread (WPF imaging needs one) without blocking the caller.</summary>
    private static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "chat-read" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    private Live LiveFor(string id) => _live.GetOrAdd(id, _ => new Live());

    /// <summary>The cached conversation, loading it on first use. Caller holds the lock.</summary>
    private Conversation? Current(Live live, string id) => live.Deleted ? null : live.Conv ??= store.Load(id);

    private static T Locked<T>(Live l, Func<T> read) { lock (l.Lock) return read(); }

    private static Conversation Clone(Conversation c) => JsonSerializer.Deserialize<Conversation>(JsonSerializer.Serialize(c, Json), Json)!;

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Raises to every subscriber; a failing subscriber never stops a reply.</summary>
    private void Raise(HubEvent e)
    {
        if (Event is not { } handlers) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action<HubEvent>>())
            try { h(e); } catch { }
    }
}
