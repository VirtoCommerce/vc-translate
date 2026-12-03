using System.Text;

namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>
/// The one text normalization used for digests, comparisons and stored values:
/// trim → Unicode NFC → line endings to <c>\n</c>.
/// </summary>
/// <remarks>
/// Trimming uses a fixed character set (space, tab, CR, LF, no-break space), not <see cref="char.IsWhiteSpace(char)"/>,
/// so the server-side port and other languages produce the same digests.
/// </remarks>
public static class TextNormalizer
{
    private static readonly char[] TrimChars = [' ', '\t', '\r', '\n', ' '];

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string s = text.Trim(TrimChars);
        if (!s.IsNormalized(NormalizationForm.FormC))
        {
            s = s.Normalize(NormalizationForm.FormC);
        }

        if (s.Contains('\r', StringComparison.Ordinal))
        {
            s = s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        return s;
    }

    /// <summary>True when both texts are equal after <see cref="Normalize"/>; null and empty are equal.</summary>
    public static bool AreEquivalent(string? left, string? right)
    {
        return string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
    }
}
