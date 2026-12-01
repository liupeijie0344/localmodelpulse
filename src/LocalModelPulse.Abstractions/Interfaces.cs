using LocalModelPulse.Domain;

namespace LocalModelPulse.Abstractions;

public interface IFeedSource
{
    Task<FetchResult> FetchAsync(SourceDefinition definition, FetchCursor cursor, CancellationToken ct);
}

public interface IHtmlCleaner
{
    string ToPlainText(string? html);
}

public interface ISourceLoader
{
    IReadOnlyList<SourceDefinition> Load(string path);
}

public interface IArticleStore
{
    Task<bool> TryAddAsync(Article article, CancellationToken ct);
    /// <summary>入库前快速判重，用来跳过已存在条目，避免为重复文章白跑 LLM。</summary>
    Task<bool> ExistsAsync(string canonicalUrl, string sourceId, string externalId, CancellationToken ct);
    /// <summary>取摘要缺失或非中文的文章，供「补中文简述」批量重跑。</summary>
    Task<IReadOnlyList<Article>> NeedChineseSummaryAsync(int take, CancellationToken ct);
    /// <summary>只更新富化字段，不动发布时间等原始信息。</summary>
    Task<bool> SaveEnrichmentAsync(Article article, CancellationToken ct);
    Task<FetchCursor> GetCursorAsync(string sourceId, CancellationToken ct);
    Task SaveCursorAsync(FetchCursor cursor, CancellationToken ct);
    Task<IReadOnlyList<Article>> RecentAsync(int take, CancellationToken ct);
    Task<IReadOnlyList<FetchCursor>> HealthAsync(CancellationToken ct);
}

public sealed record EnrichmentResult(
    string? Summary,
    ArticleKind Kind,
    string[] Tags,
    int Score,
    string By);

public interface IEnricher
{
    Task<EnrichmentResult> EnrichAsync(Article draft, string plainText, CancellationToken ct);
}
