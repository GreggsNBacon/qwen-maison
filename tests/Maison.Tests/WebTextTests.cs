using Maison.Services;

namespace Maison.Tests;

public class WebTextTests
{
    [Fact]
    public void FindLinks_trims_punctuation_and_caps_at_3()
    {
        var links = WebText.FindLinks("see https://a.com/x). and http://b.org, https://a.com/x");
        Assert.Equal(new[] { new Uri("https://a.com/x"), new Uri("http://b.org/") }, links);

        var many = WebText.FindLinks("https://a.com https://b.com https://c.com https://d.com");
        Assert.Equal(3, many.Count);
    }

    [Fact]
    public void HtmlToText_keeps_headings_and_links()
    {
        var text = WebText.HtmlToText("<h2>Hi</h2><a href=\"https://x\">y</a>");
        Assert.Contains("## Hi", text);
        Assert.Contains("[y](https://x)", text);
    }
}
