using System.IO;
using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class ChatStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"));
    private readonly ChatStore _store;

    public ChatStoreTests() => _store = new ChatStore(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private static ChatMessage Msg(string role, string text) =>
        new() { Id = Guid.NewGuid().ToString("N"), Role = role, Text = text, Created = DateTime.UtcNow };

    [Fact]
    public void Save_then_Load_round_trips_messages_and_attachments()
    {
        var c = _store.Create();
        c.Title = "Flat hunt";
        var m1 = Msg("user", "Here is a photo");
        m1.Attachments.Add(new ChatAttachment { Id = "a1", Name = "p.png", Kind = "image", File = "x-p.png" });
        c.Messages.Add(m1);
        c.Messages.Add(Msg("assistant", "Nice"));
        _store.Save(c);

        var loaded = _store.Load(c.Id);

        Assert.NotNull(loaded);
        Assert.Equal("Flat hunt", loaded!.Title);
        Assert.Equal(2, loaded.Messages.Count);
        Assert.Equal("image", loaded.Messages[0].Attachments[0].Kind);
    }

    [Fact]
    public void List_is_newest_first_and_search_matches_title_and_text()
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var c1 = _store.Create(); c1.Title = "One"; c1.Updated = t;
        var c2 = _store.Create(); c2.Title = "Two"; c2.Updated = t.AddDays(1);
        c2.Messages.Add(Msg("user", "Please review the Lease terms"));
        var c3 = _store.Create(); c3.Title = "Three"; c3.Updated = t.AddDays(2);
        _store.Save(c1); _store.Save(c2); _store.Save(c3);

        Assert.Equal(new[] { c3.Id, c2.Id, c1.Id }, _store.List().Select(s => s.Id).ToArray());
        Assert.Equal(new[] { c2.Id }, _store.List("lease").Select(s => s.Id).ToArray());
    }

    [Fact]
    public void Corrupt_file_is_skipped_by_List_and_Load_returns_null()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "0123456789ab.json"), "{\"Id\":");
        _store.Save(_store.Create());

        Assert.Single(_store.List());
        Assert.Null(_store.Load("0123456789ab"));
    }

    [Fact]
    public void Non_conversation_files_and_bad_ids_are_ignored()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "water.json"), "{}");
        _store.Save(_store.Create());

        Assert.Single(_store.List());
        Assert.Null(_store.Load("water"));
        Assert.Null(_store.Load("..\\x"));
    }

    [Fact]
    public void Delete_removes_json_and_attachment_folder()
    {
        var c = _store.Create();
        _store.Save(c);
        _store.SaveAttachment(c.Id, "a.png", new byte[] { 1, 2, 3 });

        _store.Delete(c.Id);

        Assert.False(File.Exists(Path.Combine(_root, c.Id + ".json")));
        Assert.False(Directory.Exists(Path.Combine(_root, c.Id)));
    }

    [Fact]
    public void Save_is_atomic_no_tmp_left_behind()
    {
        _store.Save(_store.Create());

        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void SaveAttachment_sanitises_name()
    {
        var c = _store.Create();
        var bytes = new byte[] { 9, 8, 7 };

        var stored = _store.SaveAttachment(c.Id, "..\\..\\evil.txt", bytes);

        Assert.DoesNotContain('\\', stored);
        Assert.DoesNotContain('/', stored);
        Assert.True(File.Exists(Path.Combine(_root, c.Id, stored)));
        Assert.Equal(bytes, _store.ReadAttachment(c.Id, stored));
    }
}
