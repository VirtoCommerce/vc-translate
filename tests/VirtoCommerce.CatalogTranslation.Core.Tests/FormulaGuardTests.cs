namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class FormulaGuardTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"http://x\")", "'=HYPERLINK(\"http://x\")")]
    [InlineData("+49 30 1234", "'+49 30 1234")]
    [InlineData("-10 % off", "'-10 % off")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tcmd", "'\tcmd")]
    [InlineData("\rcmd", "'\rcmd")]
    [InlineData("'=already quoted", "''=already quoted")]
    [InlineData("''", "'''")]
    public void Escapes_triggers(string value, string escaped)
    {
        Assert.True(FormulaGuard.NeedsEscape(value));
        Assert.Equal(escaped, FormulaGuard.Escape(value));
        Assert.Equal(value, FormulaGuard.Unescape(escaped));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("'")]
    [InlineData("'quoted'")]
    [InlineData("Cordless drill 18V")]
    [InlineData(" =not at start")]
    [InlineData("a=b")]
    public void Leaves_safe_values(string? value)
    {
        Assert.False(FormulaGuard.NeedsEscape(value));
        Assert.Equal(value, FormulaGuard.Escape(value));
        Assert.Equal(value, FormulaGuard.Unescape(value));
    }

    [Fact]
    public void Unescape_of_escape_is_identity_for_all_short_strings()
    {
        char[] alphabet = ['=', '+', '-', '@', '\'', '\t', '\r', 'a', ' '];
        foreach (string s in Strings(alphabet, 4))
        {
            Assert.Equal(s, FormulaGuard.Unescape(FormulaGuard.Escape(s)));
            string? escaped = FormulaGuard.Escape(s);
            Assert.False(escaped!.Length > 0 && escaped[0] is '=' or '+' or '-' or '@' or '\t' or '\r', $"'{escaped}' still starts with a trigger");
        }
    }

    private static IEnumerable<string> Strings(char[] alphabet, int maxLength)
    {
        IEnumerable<string> level = [string.Empty];
        for (int length = 0; length <= maxLength; length++)
        {
            List<string> next = [];
            foreach (string s in level)
            {
                yield return s;
                next.AddRange(alphabet.Select(c => s + c));
            }

            level = next;
        }
    }
}
