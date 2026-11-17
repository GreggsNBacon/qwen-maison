using System.IO;
using System.Text;

namespace Maison.Services.Chat;

/// <summary>One message as it will be sent to the model. <see cref="ImageFiles"/> are attachment <c>File</c> names.</summary>
public sealed record FitMessage(string Role, string Content, IReadOnlyList<string> ImageFiles);

/// <summary>What to send, whether older history was left out, and notes to show the user.</summary>
public sealed record FitResult(IReadOnlyList<FitMessage> Messages, bool OlderDropped, IReadOnlyList<string> Notes);

/// <summary>Decides which part of a conversation goes to the local model each turn, so Ollama never silently truncates.</summary>
public static class ContextFitter
{
    public const int ImageTokens = 1000;

    private static readonly Dictionary<string, string[]> KindWords = new()
    {
        ["image"] = new[] { "photo", "picture", "image", "screenshot" },
        ["document"] = new[] { "document", "pdf", "file", "letter", "page" },
        ["link"] = new[] { "link", "article", "page", "site" },
    };

    /// <summary>Rough token estimate for text.</summary>
    public static int Estimate(string text) => (int)Math.Ceiling(text.Length / 3.5);

    /// <summary>Fit the conversation into <paramref name="contextTokens"/>. The last message is the new user message.</summary>
    public static FitResult Fit(Conversation c, string systemPrompt, int contextTokens)
    {
        var reserve = Math.Clamp(contextTokens / 4, 1024, 8192);
        var budget = contextTokens - reserve - Estimate(systemPrompt);
        var notes = new List<string>();

        var newest = c.Messages[^1];
        var earlier = c.Messages.Take(c.Messages.Count - 1).Where(m => m.Role != "note").ToList();

        // Newest message: everything in full; if it alone is too big, cut its longest document.
        var texts = newest.Attachments.Where(a => a.Kind != "image").ToDictionary(a => a, a => a.Text ?? "");
        var newestImages = ImageFiles(newest.Attachments);
        var newestContent = Render(newest, a => a.Kind == "image" ? "" : texts[a]);
        if (Cost(newestContent, newestImages.Count) > budget && texts.Count > 0)
        {
            var longest = texts.OrderByDescending(kv => kv.Value.Length).First().Key;
            var full = texts[longest];
            var others = Cost(Render(newest, a => a == longest || a.Kind == "image" ? "" : texts[a]), newestImages.Count);
            var kept = Math.Clamp((int)((budget - others) * 3.5) - 8, 0, full.Length);
            texts[longest] = full[..kept];
            newestContent = Render(newest, a => a.Kind == "image" ? "" : texts[a]);
            if (longest.Pages > 0)
            {
                var perPage = (double)full.Length / longest.Pages;
                var k = (int)Math.Floor(kept / perPage);
                notes.Add($"Only the first {k} of {longest.Pages} pages of {longest.Name} fit. Ask about a specific part to focus on it.");
            }
            else
            {
                var pct = full.Length == 0 ? 0 : (int)(kept * 100L / full.Length);
                notes.Add($"Only the first {pct}% of {longest.Name} fit. Ask about a specific part to focus on it.");
            }
        }

        var used = Cost(newestContent, newestImages.Count);
        var result = new List<FitMessage> { new(newest.Role, newestContent, newestImages) };

        // Earlier attachments become placeholders unless the new message refers to them.
        var latestOfKind = new Dictionary<string, ChatAttachment>();
        foreach (var m in earlier)
            foreach (var a in m.Attachments) latestOfKind[a.Kind] = a;

        var dropped = false;
        for (var i = earlier.Count - 1; i >= 0; i--)
        {
            var m = earlier[i];
            var referred = m.Attachments.Where(a => IsReferred(newest.Text, a, latestOfKind)).ToHashSet();
            var content = Render(m, a => referred.Contains(a) ? a.Text ?? "" : null);
            var images = ImageFiles(referred);
            var cost = Cost(content, images.Count);
            if (used + cost > budget) { dropped = true; break; }
            used += cost;
            result.Insert(0, new FitMessage(m.Role, content, images));
        }

        return new FitResult(result, dropped, notes);
    }

    private static List<string> ImageFiles(IEnumerable<ChatAttachment> attachments) =>
        attachments.Where(a => a.Kind == "image" && a.File != null).Select(a => a.File!).ToList();

    private static int Cost(string content, int images) => Estimate(content) + ImageTokens * images;

    /// <summary>Message text plus its documents and links. <paramref name="textFor"/> gives a document's text, or null for a placeholder. Images add nothing here unless they are a placeholder.</summary>
    private static string Render(ChatMessage m, Func<ChatAttachment, string?> textFor)
    {
        var sb = new StringBuilder(m.Text);
        foreach (var a in m.Attachments)
        {
            var text = textFor(a);
            if (text == null)
                sb.Append("\n\n[earlier: ").Append(a.Name).Append(a.Pages > 0 ? $", {a.Pages} pages" : "").Append(']');
            else if (a.Kind != "image")
                sb.Append($"\n\n--- {a.Name} ---\n{text}\n--- end of {a.Name} ---");
        }
        return sb.ToString();
    }

    private static bool IsReferred(string text, ChatAttachment a, Dictionary<string, ChatAttachment> latestOfKind)
    {
        if (a.Name.Length > 0)
        {
            if (text.Contains(a.Name, StringComparison.OrdinalIgnoreCase)) return true;
            var bare = Path.GetFileNameWithoutExtension(a.Name);
            if (bare.Length > 0 && text.Contains(bare, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return KindWords.TryGetValue(a.Kind, out var words)
            && words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))
            && latestOfKind.TryGetValue(a.Kind, out var latest) && ReferenceEquals(latest, a);
    }
}
