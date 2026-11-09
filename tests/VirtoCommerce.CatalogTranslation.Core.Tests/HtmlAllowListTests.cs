namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class HtmlAllowListTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Plain text, no markup")]
    [InlineData("<p>Bürstenloser Motor, zwei Gänge, <strong>LED</strong>-Arbeitslicht.</p>")]
    [InlineData("<ul><li>One</li><li>Two</li></ul>")]
    [InlineData("<p style=\"color: red\">Rot</p>")]
    [InlineData("<a href=\"https://example.com\" target=\"_blank\" rel=\"noopener\">Link</a>")]
    [InlineData("<img src=\"https://cdn.example.com/a.png\" alt=\"A\" width=\"10\">")]
    [InlineData("<table><thead><tr><th>A</th></tr></thead><tbody><tr><td colspan=\"2\">1</td></tr></tbody></table>")]
    [InlineData("Fish &amp; chips")]
    [InlineData("<!-- note --><p>x</p>")]
    public void Accepts(string? html)
    {
        HtmlValidationResult result = HtmlAllowList.Default.Validate(html);

        Assert.True(result.IsValid, result.ToString());
        Assert.Equal("Valid HTML", result.ToString());
    }

    [Theory]
    [InlineData("<p>ok</p><script>alert(1)</script>", "<script>")]
    [InlineData("<p onclick=\"alert(1)\">x</p>", "onclick attribute on <p>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "href attribute on <a>")]
    [InlineData("<iframe src=\"https://example.com\"></iframe>", "<iframe>")]
    [InlineData("<p data-x=\"1\">x</p>", "data-x attribute on <p>")]
    [InlineData("<form><input></form>", "<form>")]
    [InlineData("<p style=\"background: url(javascript:alert(1))\">x</p>", "style attribute on <p>")]
    public void Rejects(string html, string problem)
    {
        HtmlValidationResult result = HtmlAllowList.Default.Validate(html);

        Assert.False(result.IsValid);
        Assert.Contains(problem, result.Problems);
        Assert.StartsWith("HTML not allowed: ", result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Custom_allow_list()
    {
        HtmlAllowList strict = new(["p"], [], ["https"]);

        Assert.True(strict.Validate("<p>x</p>").IsValid);
        Assert.Contains("<strong>", strict.Validate("<p><strong>x</strong></p>").Problems);
        Assert.Contains("class attribute on <p>", strict.Validate("<p class=\"a\">x</p>").Problems);
    }

    [Fact]
    public void Is_safe_to_call_in_parallel()
    {
        Parallel.For(0, 200, i =>
        {
            bool bad = i % 2 == 0;
            HtmlValidationResult r = HtmlAllowList.Default.Validate(bad ? "<script>x</script>" : "<p>x</p>");
            Assert.Equal(!bad, r.IsValid);
            Assert.Equal(bad ? 1 : 0, r.Problems.Count);
        });
    }
}
