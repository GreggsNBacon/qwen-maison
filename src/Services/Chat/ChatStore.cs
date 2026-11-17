using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maison.Models;

namespace Maison.Services.Chat;

/// <summary>
/// Stores conversations as <c>&lt;12 hex&gt;.json</c> files in a folder, with attachments under <c>&lt;id&gt;/</c>.
/// Other files in the folder are ignored.
/// </summary>
public sealed class ChatStore(string root)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Regex IdPattern = new("^[0-9a-f]{12}$", RegexOptions.Compiled);

    public static string DefaultRoot => Path.Combine(AppConfig.Folder, "chats");

    private static bool ValidId(string id) => IdPattern.IsMatch(id);
    private string JsonPath(string id) => Path.Combine(root, id + ".json");

    /// <summary>Conversations newest first; a query keeps those whose title or any message text contains it (case-insensitive).</summary>
    public IReadOnlyList<ConversationSummary> List(string? query = null)
    {
        if (!Directory.Exists(root)) return [];
        var result = new List<Conversation>();
        foreach (var file in Directory.EnumerateFiles(root, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (!ValidId(id)) continue;
            var c = Load(id);
            if (c == null) continue;
            if (!string.IsNullOrWhiteSpace(query) && !Matches(c, query.Trim())) continue;
            result.Add(c);
        }
        return result.OrderByDescending(c => c.Updated)
            .Select(c => new ConversationSummary(c.Id, c.Title, c.Updated)).ToList();
    }

    private static bool Matches(Conversation c, string q) =>
        c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.Messages.Any(m => m.Text.Contains(q, StringComparison.OrdinalIgnoreCase));

    /// <summary>Loads a conversation, or null when the id is invalid, the file is missing or it can't be read.</summary>
    public Conversation? Load(string id)
    {
        if (!ValidId(id)) return null;
        try
        {
            var path = JsonPath(id);
            return File.Exists(path) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(path), Json) : null;
        }
        catch { return null; }
    }

    /// <summary>Writes atomically: to a temp file first, then moves it over the real one.</summary>
    public void Save(Conversation c)
    {
        if (!ValidId(c.Id)) throw new ArgumentException("Invalid conversation id", nameof(c));
        Directory.CreateDirectory(root);
        var path = JsonPath(c.Id);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c, Json));
        File.Move(tmp, path, true);
    }

    public void Rename(string id, string title)
    {
        var c = Load(id);
        if (c == null) return;
        c.Title = title;
        Save(c);
    }

    /// <summary>Removes the conversation file and its attachment folder.</summary>
    public void Delete(string id)
    {
        if (!ValidId(id)) return;
        var path = JsonPath(id);
        if (File.Exists(path)) File.Delete(path);
        var dir = Path.Combine(root, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>Stores attachment bytes as <c>{8 hex}-{safe name}</c> and returns that filename.</summary>
    public string SaveAttachment(string convId, string name, byte[] data)
    {
        if (!ValidId(convId)) throw new ArgumentException("Invalid conversation id", nameof(convId));
        // Treat both separators as separators whatever the platform, then replace invalid characters.
        var leaf = name.Replace('\\', '/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
        foreach (var ch in Path.GetInvalidFileNameChars()) leaf = leaf.Replace(ch, '_');
        var stored = Guid.NewGuid().ToString("N")[..8] + "-" + leaf;
        var dir = Path.Combine(root, convId);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, stored), data);
        return stored;
    }

    /// <summary>Reads a stored attachment, or null if it doesn't exist.</summary>
    public byte[]? ReadAttachment(string convId, string file)
    {
        if (!ValidId(convId) || file != Path.GetFileName(file)) return null;
        var path = Path.Combine(root, convId, file);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>A new, empty conversation (not saved until <see cref="Save"/>).</summary>
    public Conversation Create()
    {
        var now = DateTime.UtcNow;
        return new Conversation
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Title = "New chat",
            Created = now,
            Updated = now,
        };
    }
}
