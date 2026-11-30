using LocalModelPulse.Domain;
using Xunit;

namespace LocalModelPulse.Tests;

public class CanonicalUrlTests
{
    [Theory]
    [InlineData("https://example.com/a?utm_source=x&id=1", "https://example.com/a?id=1")]
    [InlineData("https://example.com/a?fbclid=zz&ref=home&id=1", "https://example.com/a?id=1")]
    [InlineData("https://example.com/post#section-2", "https://example.com/post")]
    [InlineData("http://example.com/x", "https://example.com/x")]
    [InlineData("https://arxiv.org/abs/2401.00001v3", "https://arxiv.org/abs/2401.00001")]
    public void Normalize_ProducesStableUrl(string input, string expected)
        => Assert.Equal(expected, CanonicalUrl.Normalize(input));

    [Fact]
    public void Normalize_InvalidUrl_IsPassedThrough()
        => Assert.Equal("not a url", CanonicalUrl.Normalize("not a url"));

    [Fact]
    public void StableHash_IgnoresCaseAndPunctuation()
        => Assert.Equal(
            StableHash.OfTitle("Qwen3-8B GGUF Released!"),
            StableHash.OfTitle("qwen3 8b gguf released"));
}
