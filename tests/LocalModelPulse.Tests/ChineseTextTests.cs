using LocalModelPulse.Infrastructure;
using Xunit;

namespace LocalModelPulse.Tests;

public class ChineseTextTests
{
    [Theory]
    [InlineData("本地模型发布新版本", true)]
    [InlineData("GGUF quantization released", false)]
    [InlineData("ollama v0.12.3 发布", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ContainsChinese_DetectsCjk(string? text, bool expected)
        => Assert.Equal(expected, ChineseText.ContainsChinese(text));

    [Fact]
    public void Clip_TruncatesAndFlattensNewlines()
    {
        Assert.Equal("ab…", ChineseText.Clip("abc", 2));
        Assert.Equal("a b", ChineseText.Clip("a\r\nb", 10));
        Assert.Equal("", ChineseText.Clip(null));
    }
}
