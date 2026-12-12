using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Maison.Services;

/// <summary>
/// maison's built-in "reader": a tiny MCP server (maison.exe --mcp-reader, newline-delimited JSON-RPC on stdin/stdout)
/// that fetches a web page or online file and hands the agent clean text, in pages, so a small context window isn't
/// flooded. It needs no Node and no browser; it is the fallback when the full browser is off or can't be started.
/// </summary>
public static class ReaderMcp
{
    public const string Arg = "--mcp-reader";
    private const int DefaultChunk = 8000;
    private const int MaxChunk = 30000;

    /// <summary>Serves requests until stdin closes.</summary>
    public static async Task RunAsync()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = Console.OpenStandardOutput();
        string? line;
        while ((line = await input.ReadLineAsync()) is not null)
        {
            if (line.Trim().Length == 0) continue;
            JsonNode? reply = null;
            try { reply = await HandleAsync(JsonNode.Parse(line)); }
            catch (Exception ex) { Console.Error.WriteLine("reader: " + ex.Message); }
            if (reply is null) continue;
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n");
            await output.WriteAsync(bytes);
            await output.FlushAsync();
        }
    }

    internal static async Task<JsonNode?> HandleAsync(JsonNode? msg)
    {
        if (msg is not JsonObject req) return null;
        var method = req["method"]?.GetValue<string>();
        var id = req["id"]?.DeepClone();
        if (id is null) return null;   // notification (e.g. notifications/initialized): no reply
        JsonObject Ok(JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        JsonObject Err(int code, string text) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } };

        switch (method)
        {
            case "initialize":
                return Ok(new JsonObject
                {
                    ["protocolVersion"] = req["params"]?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "maison-reader", ["version"] = "1.0" },
                });
            case "ping":
                return Ok(new JsonObject());
            case "tools/list":
                return Ok(new JsonObject { ["tools"] = new JsonArray(ToolDef()) });
            case "tools/call":
                var args = req["params"]?["arguments"] as JsonObject ?? new JsonObject();
                if (req["params"]?["name"]?.GetValue<string>() != "read_url") return Err(-32602, "Unknown tool");
                string text; bool bad = false;
                try { text = await ReadUrlAsync(args); }
                catch (Exception ex) { text = "Could not read that URL: " + ex.Message; bad = true; }
                return Ok(new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                    ["isError"] = bad,
                });
            default:
                return Err(-32601, "Method not found");
        }
    }

    private static JsonObject ToolDef() => new()
    {
        ["name"] = "read_url",
        ["description"] = "Fetch a web page or online text file (HTML, plain text, JSON, Markdown, source code, GitHub files) and return it as clean text. " +
                          "Long pages are returned in parts: pass 'start' (a character offset) to continue where the previous part ended. " +
                          "Does not run JavaScript; if the page comes back empty or incomplete, use the browser tools instead.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["url"] = new JsonObject { ["type"] = "string", ["description"] = "http(s) address to read" },
                ["start"] = new JsonObject { ["type"] = "integer", ["description"] = "Character offset to start from (default 0)" },
                ["max_chars"] = new JsonObject { ["type"] = "integer", ["description"] = $"Most characters to return (default {DefaultChunk}, max {MaxChunk})" },
            },
            ["required"] = new JsonArray("url"),
        },
    };

    private static async Task<string> ReadUrlAsync(JsonObject args)
    {
        var raw = args["url"]?.ToString()?.Trim() ?? "";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("give a full http:// or https:// address");
        int start = Math.Max(0, args["start"] is { } s ? (int)s.GetValue<double>() : 0);
        int max = Math.Clamp(args["max_chars"] is { } m ? (int)m.GetValue<double>() : DefaultChunk, 500, MaxChunk);

        var text = await WebText.FetchTextAsync(uri, CancellationToken.None);
        uri = WebText.RawGitHub(uri);

        if (text.Trim().Length == 0) return $"{uri}\n(The page has no readable text; it probably builds itself with JavaScript. Use the browser tools.)";
        if (start >= text.Length) return $"{uri}\n(End of page: it is {text.Length} characters long.)";
        var part = text.Substring(start, Math.Min(max, text.Length - start));
        var end = start + part.Length;
        var head = $"{uri}  [characters {start}-{end} of {text.Length}]\n\n";
        return head + part + (end < text.Length ? $"\n\n[More: call read_url again with start={end}]" : "\n\n[End of page]");
    }

    internal static string HtmlToText(string html) => WebText.HtmlToText(html);
}
