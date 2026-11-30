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
