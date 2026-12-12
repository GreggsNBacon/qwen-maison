using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Maison.Services.Chat;

/// <summary>
/// Builds the chat page: one HTML document with the stylesheet, the bundled markdown libraries and the page script
/// inlined, shared by the in-app viewer (WebView2) and the phone portal (WebSocket).
/// </summary>
public static partial class ChatPage
{
    private static readonly Dictionary<string, string> Cache = [];
    private static readonly Dictionary<string, string> Pages = [];

    /// <summary>The text of an embedded chat asset, e.g. "chat.css" or "vendor/purify.min.js".</summary>
    public static string Res(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var v)) return v;
            var asm = Assembly.GetExecutingAssembly();
            // MSBuild writes RecursiveDir with the platform's separator, so match without regard to / or \.
            var want = ("chat/" + name).Replace('\\', '/');
            var found = asm.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/').Equals(want, StringComparison.OrdinalIgnoreCase))
                        ?? throw new FileNotFoundException("Missing embedded resource " + want);
            using var s = asm.GetManifestResourceStream(found)!;
            using var r = new StreamReader(s);
            var text = r.ReadToEnd();
            text = SourceMap().Replace(text, "");
            // Scripts and styles are inlined into a <script>/<style> element: nothing in them may close it early.
            if (!name.EndsWith(".html", StringComparison.Ordinal))
                text = text.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase)
                           .Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
            return Cache[name] = text;
        }
    }

    [GeneratedRegex(@"^//# sourceMappingURL=.*$", RegexOptions.Multiline)]
    private static partial Regex SourceMap();

    [GeneratedRegex(@"\{\{(css|vendor|js|mode)\}\}")]
    private static partial Regex Placeholder();

    /// <summary>
    /// The page. <paramref name="mode"/> is "webview" (the page talks through <c>window.chrome.webview</c>) or "ws" (it talks to
    /// <c>/ws/chat</c> on the page's own address, reconnecting as needed, and links to the PC page at <c>/pc</c>).
    /// </summary>
    public static string Build(string mode)
    {
        if (mode != "webview" && mode != "ws") throw new ArgumentException("mode must be \"webview\" or \"ws\"", nameof(mode));
        lock (Pages)
        {
            if (Pages.TryGetValue(mode, out var cached)) return cached;
            var vendor = Res("vendor/marked.umd.js") + "\n</script>\n<script>\n" + Res("vendor/purify.min.js");
            // One pass over the template, so text inserted from the assets is never searched for placeholders.
            return Pages[mode] = Placeholder().Replace(Res("chat.html"), m => m.Groups[1].Value switch
            {
                "css" => Res("chat.css"),
                "vendor" => vendor,
                "js" => Res("chat.js"),
                _ => mode,
            });
        }
    }
}
