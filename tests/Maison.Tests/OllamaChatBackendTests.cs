using Maison.Services.Chat;

namespace Maison.Tests;

public sealed class OllamaChatBackendTests
{
    private static List<StreamEvent> Parse(string json) => OllamaChatBackend.ParseLine(json).ToList();

    [Fact]
    public void Content_chunk_yields_ContentDelta()
    {
        var ev = Parse("""{"message":{"role":"assistant","content":"Hel"},"done":false}""");
        Assert.Equal(new StreamEvent[] { new ContentDelta("Hel") }, ev);
    }

    [Fact]
    public void Thinking_chunk_yields_ThinkingDelta()
    {
        var ev = Parse("""{"message":{"role":"assistant","content":"","thinking":"hmm"},"done":false}""");
        Assert.Equal(new StreamEvent[] { new ThinkingDelta("hmm") }, ev);
    }

    [Fact]
    public void Done_chunk_yields_StreamDone_with_counts()
    {
        var ev = Parse("""{"message":{"role":"assistant","content":""},"done":true,"prompt_eval_count":12,"eval_count":34}""");
        Assert.Equal(new StreamEvent[] { new StreamDone(12, 34) }, ev);
    }

    [Fact]
    public void Error_line_throws_with_message()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Parse("""{"error":"model not found"}"""));
        Assert.Equal("model not found", ex.Message);
    }

    [Fact]
    public void Blank_line_yields_nothing()
    {
        Assert.Empty(Parse("   "));
    }
}
