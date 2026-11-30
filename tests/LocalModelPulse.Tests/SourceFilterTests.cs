using LocalModelPulse.Domain;
using LocalModelPulse.Infrastructure;
using Xunit;

namespace LocalModelPulse.Tests;

public sealed class SourceFilterTests
{
    [Fact]
    public void Passes_UsesIncludeAndExcludeKeywords()
    {
        var def = new SourceDefinition
        {
            IncludeKeywords = ["gguf", "llama.cpp"],
            ExcludeKeywords = ["test"]
        };

        Assert.True(SourceFilter.Passes(def, "Qwen GGUF", "local llama.cpp quantization"));
        Assert.False(SourceFilter.Passes(def, "Random post", "nothing relevant"));
        Assert.False(SourceFilter.Passes(def, "test gguf model", "llama.cpp"));
    }

    [Theory]
    [InlineData("someone/test-model", true)]
    [InlineData("someone/debug-gguf", true)]
    [InlineData("someone/playground-v2", true)]
    [InlineData("someone/latest-gguf", false)]
    [InlineData("microsoft/Phi-3-mini-4k-instruct-gguf", false)]
    public void IsNoisyModelId_FiltersSegmentsWithoutHurtingLatest(string id, bool expected)
    {
        Assert.Equal(expected, SourceFilter.IsNoisyModelId(id));
    }
}
