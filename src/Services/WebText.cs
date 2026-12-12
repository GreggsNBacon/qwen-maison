using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace Maison.Services;

/// <summary>Fetches web pages and online files as plain text, and finds links in text. Shared by the reader MCP server and the chat.</summary>
public static class WebText
{
    private static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        h.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain,application/json,*/*;q=0.8");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en;q=0.9");
        return h;
    }

    /// <summary>Downloads a page or text file (up to 5 MB) and returns it as readable text. Throws InvalidOperationException with a user-facing reason when it can't.</summary>
    public static async Task<string> FetchTextAsync(Uri url, CancellationToken ct)
    {
        var uri = RawGitHub(url);
        using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        var type = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"the site answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
        if (type.StartsWith("image/") || type.StartsWith("audio/") || type.StartsWith("video/") || type is "application/zip" or "application/octet-stream" or "application/pdf")
            throw new InvalidOperationException($"that is a {type} file, which the reader can't turn into text");

        var bytes = await ReadCappedAsync(resp, 5_000_000, ct);
        var body = Decode(bytes, resp.Content.Headers.ContentType?.CharSet);
        return type is "text/html" or "application/xhtml+xml" || (type == "" && body.TrimStart().StartsWith('<')) ? HtmlToText(body) : body;
    }

    /// <summary>Up to three distinct http/https links found in the text, in order, without trailing punctuation.</summary>
    public static IReadOnlyList<Uri> FindLinks(string text)
    {
        var found = new List<Uri>();
        foreach (Match m in Regex.Matches(text ?? "", @"https?://[^\s<>""]+", RegexOptions.IgnoreCase))
        {
            var raw = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '\'', '"');
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) continue;
            if (found.Contains(u)) continue;
            found.Add(u);
            if (found.Count == 3) break;
        }
        return found;
    }

    internal static Uri RawGitHub(Uri u)
    {
        if (u.Host != "github.com") return u;
        var m = Regex.Match(u.AbsolutePath, @"^/([^/]+)/([^/]+)/blob/(.+)$");
        return m.Success ? new Uri($"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}") : u;
    }

    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage resp, int cap, CancellationToken ct)
    {
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length >= cap) break;
        }
        return ms.ToArray();
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        try { if (!string.IsNullOrWhiteSpace(charset)) return Encoding.GetEncoding(charset.Trim('"')).GetString(bytes); }
        catch { /* unknown charset: fall back to UTF-8 */ }
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Strips a page down to its readable text, keeping headings, lists, links and code in a light Markdown form.</summary>
    public static string HtmlToText(string html)
    {
        var h = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline);
        h = Regex.Replace(h, @"<(script|style|noscript|svg|head|template|iframe|nav|footer|form)\b.*?</\1\s*>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<h([1-6])\b[^>]*>", m => "\n\n" + new string('#', int.Parse(m.Groups[1].Value)) + " ", RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<li\b[^>]*>", "\n- ", RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<a\b[^>]*?href\s*=\s*[""']([^""'#][^""']*)[""'][^>]*>(.*?)</a\s*>",
            m => { var t = Regex.Replace(m.Groups[2].Value, "<[^>]+>", "").Trim(); return t.Length == 0 ? "" : $"[{t}]({m.Groups[1].Value})"; },
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<(br|hr)\b[^>]*>|</(p|div|section|article|tr|table|ul|ol|pre|blockquote|h[1-6]|li)\s*>", "\n", RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<[^>]+>", "");
        h = WebUtility.HtmlDecode(h);
        h = Regex.Replace(h, @"[ \t\f\v ]+", " ");
        h = Regex.Replace(h, @" *\n *", "\n");
        h = Regex.Replace(h, @"\n{3,}", "\n\n");
        return h.Trim();
    }
}
