using System.Text.Json;
using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using LocalModelPulse.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Worker;

public sealed record PipelineOptions(
    string SourcesFile,
    string UserAgent,
    int MaxConcurrency,
    int BodyLimit);

public sealed class Pipeline
{
    private readonly IServiceScopeFactory _scopes;
    private readonly PipelineOptions _options;
    private readonly ILogger<Pipeline> _log;

    public Pipeline(IServiceScopeFactory scopes, PipelineOptions options, ILogger<Pipeline> log)
    {
        _scopes = scopes;
        _options = options;
        _log = log;
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<SourceDefinition> sources;
        using (var rootScope = _scopes.CreateScope())
        {
            sources = rootScope.ServiceProvider.GetRequiredService<ISourceLoader>()
                .Load(_options.SourcesFile);
        }

        if (sources.Count == 0)
        {
            _log.LogWarning("没有可用信源，检查 {File}", _options.SourcesFile);
            return;
        }

        using var gate = new SemaphoreSlim(_options.MaxConcurrency);
        var tasks = sources.Select(async def =>
        {
            await gate.WaitAsync(ct);
            try { await ProcessSourceAsync(def, ct); }
            finally { gate.Release(); }
        });

        await Task.WhenAll(tasks);
        _log.LogInformation("本轮完成，共 {Count} 个信源", sources.Count);
    }

    private async Task ProcessSourceAsync(SourceDefinition def, CancellationToken ct)
    {
        // 每个源独立 scope：EF Core DbContext 不是线程安全的，不能跨并发任务共用
        using var scope = _scopes.CreateScope();
        var sp = scope.ServiceProvider;

        var store = sp.GetRequiredService<IArticleStore>();
        var cleaner = sp.GetRequiredService<IHtmlCleaner>();
        var enricher = sp.GetRequiredService<IEnricher>();

        var cursor = await store.GetCursorAsync(def.Id, ct);
        if (cursor.Health == SourceHealth.Disabled) return;

        // HuggingFaceModels 是 JSON API，不能走 RSS/Atom 解析；其余仍用统一 Syndication 源。
        IFeedSource source = def.Kind == SourceKind.HuggingFaceModels
            ? new HuggingFaceHubSource(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<HuggingFaceHubSource>>(),
                _options.UserAgent)
            : new SyndicationSource(
                sp.GetRequiredService<IHttpClientFactory>(),
                cleaner,
                sp.GetRequiredService<ILogger<SyndicationSource>>(),
                _options.UserAgent);

        try
        {
            var result = await source.FetchAsync(def, cursor, ct);
            var added = 0;
            var skipped = 0;

            if (!result.NotModified)
            {
                foreach (var raw in result.Items)
                {
                    var canonical = CanonicalUrl.Normalize(raw.Url);

                    // 先判重再富化：重复文章没必要再烧一次 LLM 请求/等待。
                    // TryAddAsync 仍保留判重，兜底并发源撞唯一索引的情况。
                    if (await store.ExistsAsync(canonical, def.Id, raw.ExternalId, ct))
                    {
                        skipped++;
                        continue;
                    }

                    var plain = cleaner.ToPlainText(raw.Html);
                    if (plain.Length > _options.BodyLimit) plain = plain[.._options.BodyLimit];

                    var now = DateTimeOffset.UtcNow;
                    var draft = new Article
                    {
                        SourceId = def.Id,
                        ExternalId = raw.ExternalId,
                        CanonicalUrl = canonical,
                        ContentHash = StableHash.OfTitle(raw.Title),
                        Title = raw.Title,
                        Url = raw.Url,
                        PublishedAt = raw.PublishedAt,
                        FirstSeenAt = now,
                        UpdatedAt = now
                    };

                    var e = await enricher.EnrichAsync(draft, plain, ct);
                    draft.Summary = e.Summary;
                    draft.Kind = e.Kind;
                    draft.Tags = JsonSerializer.Serialize(e.Tags);
                    draft.Score = e.Score;
                    draft.EnrichedBy = e.By;

                    if (await store.TryAddAsync(draft, ct)) added++;
                }

                cursor.ETag = result.ETag ?? cursor.ETag;
                cursor.LastModified = result.LastModified ?? cursor.LastModified;
                if (result.Items.Count > 0)
                    cursor.LastSeenPublishedAt = result.Items.Max(i => i.PublishedAt);
            }

            cursor.LastFetchedAt = DateTimeOffset.UtcNow;
            cursor.ConsecutiveFailures = 0;
            cursor.Health = SourceHealth.Healthy;
            await store.SaveCursorAsync(cursor, ct);

            _log.LogInformation("[{Source}] 新增 {Added} / 候选 {Total} / 跳过重复 {Skipped}",
                def.Id, added, result.Items.Count, skipped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            cursor.ConsecutiveFailures++;
            cursor.LastFetchedAt = DateTimeOffset.UtcNow;
            if (cursor.ConsecutiveFailures >= 3) cursor.Health = SourceHealth.Degraded;

            try { await store.SaveCursorAsync(cursor, ct); }
            catch { /* 游标写失败也不能阻断其他源 */ }

            _log.LogWarning(ex, "[{Source}] 抓取失败，连续 {N} 次", def.Id, cursor.ConsecutiveFailures);
        }
    }
}
