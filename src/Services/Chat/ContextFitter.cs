using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Maison.Services.Chat;

/// <summary>One message as it will be sent to the model. <see cref="ImageFiles"/> are attachment <c>File</c> names.</summary>
public sealed record FitMessage(string Role, string Content, IReadOnlyList<string> ImageFiles);

/// <summary>What to send, whether older history was left out, and notes to show the user. <see cref="TooLarge"/> means the new message cannot fit even after cutting documents; do not send.</summary>
public sealed record FitResult(IReadOnlyList<FitMessage> Messages, bool OlderDropped, IReadOnlyList<string> Notes, bool TooLarge = false);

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

        if (c.Messages.Count == 0) return new FitResult(new List<FitMessage>(), false, notes);

        var newest = c.Messages[^1];
        var earlier = c.Messages.Take(c.Messages.Count - 1).Where(m => m.Role != "note").ToList();

        // Newest message: everything in full; if too big, cut documents longest-first until it fits.
        var texts = newest.Attachments.Where(a => a.Kind != "image").ToDictionary(a => a, a => a.Text ?? "");
        var newestImages = ImageFiles(newest.Attachments);
        var gone = new HashSet<ChatAttachment>();
        string RenderNewest(Func<ChatAttachment, string> text) =>
            Render(newest, a => a.Kind == "image" ? "" : gone.Contains(a) ? null : text(a), a => $"[{a.Name} didn't fit]");
        var newestContent = RenderNewest(a => texts[a]);
        var fullContent = newestContent;
        var cutNotes = new List<string>();
        var cutDocs = new HashSet<ChatAttachment>();
        while (Cost(newestContent, newestImages.Count) > budget)
        {
            var longest = texts.Where(kv => !cutDocs.Contains(kv.Key) && kv.Value.Length > 0)
                .OrderByDescending(kv => kv.Value.Length).Select(kv => kv.Key).FirstOrDefault();
            if (longest == null) break;
            cutDocs.Add(longest);
            var full = texts[longest];
            texts[longest] = "";
            var others = Cost(RenderNewest(a => texts[a]), newestImages.Count);
            var kept = Math.Clamp((int)((budget - others) * 3.5) - 8, 0, full.Length);
            texts[longest] = full[..kept];
            if (kept == 0)
            {
                gone.Add(longest);
                newestContent = RenderNewest(a => texts[a]);
                cutNotes.Add($"{longest.Name} didn't fit at all. Send it on its own in a new message to ask about it.");
                continue;
            }
            newestContent = RenderNewest(a => texts[a]);
            if (longest.Pages > 0)
            {
                var perPage = (double)full.Length / longest.Pages;
                var k = (int)Math.Floor(kept / perPage);
                cutNotes.Add($"Only the first {k} of {longest.Pages} pages of {longest.Name} fit. Ask about a specific part to focus on it.");
            }
            else
            {
                var pct = (int)(kept * 100L / full.Length);
                cutNotes.Add($"Only the first {pct}% of {longest.Name} fit. Ask about a specific part to focus on it.");
            }
        }

        if (Cost(newestContent, newestImages.Count) > budget)
        {
            notes.Add("This message is too big for the AI to read in one go. Try a shorter message or fewer files.");
            return new FitResult(new List<FitMessage> { new(newest.Role, fullContent, newestImages) }, false, notes, true);
        }
        notes.AddRange(cutNotes);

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
    private static string Render(ChatMessage m, Func<ChatAttachment, string?> textFor, Func<ChatAttachment, string>? placeholder = null)
    {
        var sb = new StringBuilder(m.Text);
        foreach (var a in m.Attachments)
        {
            var text = textFor(a);
            if (text == null)
                sb.Append("\n\n").Append(placeholder?.Invoke(a) ?? $"[earlier: {a.Name}{(a.Pages > 0 ? $", {a.Pages} pages" : "")}]");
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
            if (bare.Length >= 4 && Regex.IsMatch(text, @"\b" + Regex.Escape(bare) + @"\b", RegexOptions.IgnoreCase)) return true;
        }
        return KindWords.TryGetValue(a.Kind, out var words)
            && words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))
            && latestOfKind.TryGetValue(a.Kind, out var latest) && ReferenceEquals(latest, a);
    }
}
