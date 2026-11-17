using System.Text.RegularExpressions;
using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class ContextFitterTests
{
    private static ChatMessage Msg(string role, string text) =>
        new() { Id = Guid.NewGuid().ToString("N"), Role = role, Text = text, Created = DateTime.UtcNow };

    private static ChatAttachment Doc(string name, int chars, int pages) =>
        new() { Id = name, Name = name, Kind = "document", Text = new string('x', chars), Pages = pages };

    private static int Total(FitResult r) =>
        r.Messages.Sum(m => ContextFitter.Estimate(m.Content) + ContextFitter.ImageTokens * m.ImageFiles.Count);

    private static Conversation LeaseChat(string newText)
    {
        var c = new Conversation();
        var m1 = Msg("user", "Please read this");
        m1.Attachments.Add(Doc("lease.pdf", 5000, 12));
        c.Messages.Add(m1);
        c.Messages.Add(Msg("assistant", "Done."));
        c.Messages.Add(Msg("user", newText));
        return c;
    }

    [Fact]
    public void Short_chat_sends_everything_in_order()
    {
        var c = new Conversation();
        c.Messages.Add(Msg("user", "one"));
        c.Messages.Add(Msg("assistant", "two"));
        c.Messages.Add(Msg("user", "three"));
        c.Messages.Add(Msg("assistant", "four"));

        var r = ContextFitter.Fit(c, "sys", 32768);

        Assert.Equal(new[] { "one", "two", "three", "four" }, r.Messages.Select(m => m.Content));
        Assert.Equal(new[] { "user", "assistant", "user", "assistant" }, r.Messages.Select(m => m.Role));
        Assert.False(r.OlderDropped);
    }

    [Fact]
    public void Notes_are_never_sent()
    {
        var c = new Conversation();
        c.Messages.Add(Msg("user", "hello"));
        c.Messages.Add(Msg("note", "Can't remember the start"));
        c.Messages.Add(Msg("user", "again"));

        var r = ContextFitter.Fit(c, "sys", 32768);

        Assert.Equal(2, r.Messages.Count);
        Assert.DoesNotContain(r.Messages, m => m.Role == "note");
    }

    [Fact]
    public void Old_attachment_becomes_placeholder()
    {
        var r = ContextFitter.Fit(LeaseChat("thanks!"), "sys", 32768);

        Assert.Contains("[earlier: lease.pdf, 12 pages]", r.Messages[0].Content);
        Assert.DoesNotContain("xxxxx", r.Messages[0].Content);
    }

    [Fact]
    public void Old_attachment_resent_when_named()
    {
        var r = ContextFitter.Fit(LeaseChat("what does lease.pdf say about pets"), "sys", 32768);

        Assert.Contains("xxxxx", r.Messages[0].Content);
        Assert.Contains("--- lease.pdf ---", r.Messages[0].Content);
    }

    [Fact]
    public void Old_attachment_resent_when_kind_word_used()
    {
        var r = ContextFitter.Fit(LeaseChat("in the document, what is the notice period?"), "sys", 32768);

        Assert.Contains("xxxxx", r.Messages[0].Content);
    }

    [Fact]
    public void Long_chat_drops_oldest_and_flags()
    {
        var c = new Conversation();
        for (var i = 0; i < 200; i++)
            c.Messages.Add(Msg(i % 2 == 0 ? "user" : "assistant", new string('a', 2000)));
        c.Messages.Add(Msg("user", "newest question"));

        var r = ContextFitter.Fit(c, "sys", 32768);

        Assert.True(r.OlderDropped);
        Assert.Equal("newest question", r.Messages[^1].Content);
        Assert.True(r.Messages.Count < 201);
        Assert.True(Total(r) <= 32768 - 8192 - ContextFitter.Estimate("sys"));
    }

    [Fact]
    public void Oversized_new_document_is_cut_with_note()
    {
        var c = new Conversation();
        var m = Msg("user", "summarise this");
        m.Attachments.Add(Doc("big.pdf", 400_000, 120));
        c.Messages.Add(m);

        var r = ContextFitter.Fit(c, "sys", 32768);

        var note = Assert.Single(r.Notes);
        Assert.Matches(new Regex(@"^Only the first \d+ of 120 pages of .+ fit\."), note);
        Assert.True(Total(r) <= 32768 - 8192 - ContextFitter.Estimate("sys"));
    }

    [Fact]
    public void Images_only_on_newest_or_referred()
    {
        var c = new Conversation();
        var m1 = Msg("user", "look");
        m1.Attachments.Add(new ChatAttachment { Id = "i1", Name = "a.png", Kind = "image", File = "stored-a.png" });
        c.Messages.Add(m1);
        c.Messages.Add(Msg("assistant", "nice"));
        var m3 = Msg("user", "hi");
        m3.Attachments.Add(new ChatAttachment { Id = "i2", Name = "b.png", Kind = "image", File = "stored-b.png" });
        c.Messages.Add(m3);

        var r = ContextFitter.Fit(c, "sys", 32768);

        Assert.Empty(r.Messages[0].ImageFiles);
        Assert.Equal(new[] { "stored-b.png" }, r.Messages[2].ImageFiles);
    }
}
