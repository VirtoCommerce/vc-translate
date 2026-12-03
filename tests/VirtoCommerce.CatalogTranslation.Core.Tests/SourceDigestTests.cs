namespace VirtoCommerce.CatalogTranslation.Core.Tests;

public class SourceDigestTests
{
    /// <summary>
    /// Golden vectors, computed independently (Python: trim ' \t\r\n ' → NFC → \n line endings → SHA-256 → 16 hex).
    /// Never change these: exported files and the future server-side core depend on them.
    /// </summary>
    [Theory]
    [InlineData("", "e3b0c44298fc1c14")]
    [InlineData("Cordless drill 18V", "d16ba958fd564da6")]
    [InlineData("Akku-Bohrschrauber 18V", "4bf2025c5c713ed7")]
    [InlineData("<p>Brushless motor, two speeds, <strong>LED</strong> work light.</p>", "0a681138208dcb8e")]
    [InlineData("Bürstenloser Motor", "67f204c0123ebb16")]
    [InlineData("Tuyau d'arrosage 25m", "600c06228e991e22")]
    [InlineData("line1\nline2\nline3", "6bb6a5ad9b9c43a7")]
    [InlineData("日本語の説明", "402a91c5bfb832f6")]
    public void Golden_vectors(string source, string digest)
    {
        Assert.Equal(digest, SourceDigest.Compute(source));
    }

    [Theory]
    [InlineData("  Cordless drill 18V \r\n", "Cordless drill 18V")]
    [InlineData(" Cordless drill 18V\t", "Cordless drill 18V")]
    [InlineData("Bürstenloser Motor", "Bürstenloser Motor")]
    [InlineData("line1\r\nline2\rline3", "line1\nline2\nline3")]
    public void Normalization_makes_digests_equal(string a, string b)
    {
        Assert.Equal(SourceDigest.Compute(b), SourceDigest.Compute(a));
    }

    [Fact]
    public void Null_is_empty()
    {
        Assert.Equal("e3b0c44298fc1c14", SourceDigest.Compute(null));
    }

    [Fact]
    public void Inner_whitespace_and_case_matter()
    {
        Assert.NotEqual(SourceDigest.Compute("Cordless drill"), SourceDigest.Compute("Cordless  drill"));
        Assert.NotEqual(SourceDigest.Compute("Cordless drill"), SourceDigest.Compute("cordless drill"));
    }

    [Theory]
    [InlineData("d16ba958fd564da6", true)]
    [InlineData(" D16BA958FD564DA6 ", true)]
    [InlineData("d16ba958fd564da7", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Matches(string? digest, bool expected)
    {
        Assert.Equal(expected, SourceDigest.Matches(digest, "Cordless drill 18V"));
    }

    [Fact]
    public void Digest_is_16_lower_case_hex()
    {
        string d = SourceDigest.Compute("anything");
        Assert.Equal(SourceDigest.Length, d.Length);
        Assert.Matches("^[0-9a-f]{16}$", d);
    }
}
