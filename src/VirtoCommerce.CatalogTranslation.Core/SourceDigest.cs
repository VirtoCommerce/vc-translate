using System.Security.Cryptography;
using System.Text;

namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>
/// The <c>Source Digest</c> column (BR-3): SHA-256 of the UTF-8 bytes of <see cref="TextNormalizer.Normalize"/>(source),
/// as the first 16 lower-case hex characters. Null and empty sources digest the empty string.
/// </summary>
/// <remarks>Frozen by golden vectors in the tests: the server-side core must produce the same values.</remarks>
public static class SourceDigest
{
    public const int Length = 16;

    public static string Compute(string? source)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(TextNormalizer.Normalize(source)));
        return string.Create(Length, hash, static (span, bytes) =>
        {
            const string hex = "0123456789abcdef";
            for (int i = 0; i < span.Length / 2; i++)
            {
                span[2 * i] = hex[bytes[i] >> 4];
                span[(2 * i) + 1] = hex[bytes[i] & 0xF];
            }
        });
    }

    /// <summary>True when <paramref name="digest"/> (case-insensitive, trimmed) is the digest of <paramref name="source"/>.</summary>
    public static bool Matches(string? digest, string? source)
    {
        return !string.IsNullOrWhiteSpace(digest)
            && string.Equals(digest.Trim(), Compute(source), StringComparison.OrdinalIgnoreCase);
    }
}
