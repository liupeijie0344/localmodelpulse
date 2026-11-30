using LocalModelPulse.Domain;

namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 各信源共用的关键词过滤与低质量模型降噪。
/// </summary>
public static class SourceFilter
{
    private static readonly string[] NoiseSegments =
    [
        "test", "tests", "testing", "debug", "tmp", "temp",
        "scratch", "playground", "example", "examples", "demo"
    ];

    public static bool Passes(SourceDefinition def, string title, string plain)
    {
        var hay = (title + " " + plain).ToLowerInvariant();

        if (def.ExcludeKeywords.Length > 0 &&
            def.ExcludeKeywords.Any(k => !string.IsNullOrWhiteSpace(k) &&
                                         hay.Contains(k.Trim().ToLowerInvariant(), StringComparison.Ordinal)))
            return false;

        if (def.IncludeKeywords.Length == 0) return true;

        return def.IncludeKeywords.Any(k => !string.IsNullOrWhiteSpace(k) &&
                                            hay.Contains(k.Trim().ToLowerInvariant(), StringComparison.Ordinal));
    }

    /// <summary>HF Hub 上大量 test/debug/示例仓库，按 id 分段过滤，避免误伤 latest 之类正常名字。</summary>
    public static bool IsNoisyModelId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return true;

        var segments = id.ToLowerInvariant()
            .Split(['/', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(s => NoiseSegments.Contains(s, StringComparer.OrdinalIgnoreCase));
    }
}
