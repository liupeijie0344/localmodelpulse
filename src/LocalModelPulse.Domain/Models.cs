namespace LocalModelPulse.Domain;

public enum ArticleKind
{
    Unknown,
    Release,
    ModelRelease,
    BlogPost,
    CommunityPost,
    Paper,
    Benchmark,
    Tutorial
}

public enum SourceKind
{
    Rss,
    Atom,
    GithubReleaseAtom,
    HuggingFaceModels
}

public enum SourceHealth
{
    Healthy,
    Degraded,
    Disabled
}

/// <summary>信源定义，直接由 config/sources.yaml 反序列化。</summary>
public sealed class SourceDefinition
{
    public string Id { get; init; } = "";
    public SourceKind Kind { get; init; } = SourceKind.Rss;
    public string Url { get; init; } = "";
    public string Tier { get; init; } = "T2";
    public string[] Tags { get; init; } = [];
    public string[] IncludeKeywords { get; init; } = [];
    public string[] ExcludeKeywords { get; init; } = [];
    public int MinScore { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>抓取器返回的原始条目，尚未去重与富化。</summary>
public sealed class RawItem
{
    public required string ExternalId { get; init; }
    public required string Title { get; init; }
    public required string Url { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }
    public string? Html { get; init; }
    public string? Author { get; init; }
    public int? Score { get; init; }
}

/// <summary>一次抓取的结果，携带条件请求所需的游标信息。</summary>
public sealed class FetchResult
{
    public required string SourceId { get; init; }
    public IReadOnlyList<RawItem> Items { get; init; } = [];
    public bool NotModified { get; init; }
    public string? ETag { get; init; }
    public string? LastModified { get; init; }
}

public sealed class Article
{
    public long Id { get; set; }
    public string SourceId { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string CanonicalUrl { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset PublishedAt { get; set; }
    public string? Summary { get; set; }
    public ArticleKind Kind { get; set; } = ArticleKind.Unknown;
    /// <summary>JSON 数组字符串，避免为标签单独建表。</summary>
    public string Tags { get; set; } = "[]";
    public int Score { get; set; }
    public string? EnrichedBy { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>每源一个游标，实现增量抓取与失败降频。</summary>
public sealed class FetchCursor
{
    public string SourceId { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public DateTimeOffset? LastSeenPublishedAt { get; set; }
    public DateTimeOffset LastFetchedAt { get; set; }
    public int ConsecutiveFailures { get; set; }
    public SourceHealth Health { get; set; } = SourceHealth.Healthy;
}
