using System.Net;
using System.ServiceModel.Syndication;
using System.Xml;
using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Infrastructure;

/// <summary>
/// 统一处理 RSS 2.0 / Atom 1.0，GitHub releases.atom 也走这里。
/// 单源失败由 Pipeline 隔离，这里不吞异常。
/// </summary>
public sealed class SyndicationSource : IFeedSource
{
    private readonly IHttpClientFactory _http;
    private readonly IHtmlCleaner _cleaner;
    private readonly ILogger<SyndicationSource> _log;
    private readonly string _userAgent;

    public SyndicationSource(
        IHttpClientFactory http,
        IHtmlCleaner cleaner,
        ILogger<SyndicationSource> log,
        string userAgent = "LocalModelPulse/1.0")
    {
        _http = http;
        _cleaner = cleaner;
        _log = log;
        _userAgent = userAgent;
    }

    public async Task<FetchResult> FetchAsync(SourceDefinition def, FetchCursor cursor, CancellationToken ct)
    {
        var client = _http.CreateClient("feeds");

        using var req = new HttpRequestMessage(HttpMethod.Get, def.Url);
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        req.Headers.TryAddWithoutValidation(
            "Accept", "application/atom+xml, application/rss+xml, application/xml, text/xml, */*");

        if (!string.IsNullOrEmpty(cursor.ETag))
            req.Headers.TryAddWithoutValidation("If-None-Match", cursor.ETag);
        if (!string.IsNullOrEmpty(cursor.LastModified))
            req.Headers.TryAddWithoutValidation("If-Modified-Since", cursor.LastModified);

        using var resp = await client.SendAsync(req, ct);
        var etag = resp.Headers.ETag?.Tag;
        var lastModified = resp.Content.Headers.LastModified?.ToString("R");

        if (resp.StatusCode == HttpStatusCode.NotModified)
        {
            return new FetchResult
            {
                SourceId = def.Id,
                NotModified = true,
                ETag = etag ?? cursor.ETag,
                LastModified = lastModified ?? cursor.LastModified
            };
        }

        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            CloseInput = false
        });
        var feed = SyndicationFeed.Load(reader);

        var now = DateTimeOffset.UtcNow;
        var items = new List<RawItem>();

        foreach (var entry in feed.Items)
        {
            var link = entry.Links.FirstOrDefault(l => l.RelationshipType == "alternate")?.Uri
                       ?? entry.Links.FirstOrDefault()?.Uri;
            var url = link?.ToString() ?? entry.Id;
            if (string.IsNullOrWhiteSpace(url)) continue;

            var title = (entry.Title?.Text ?? "").Trim();
            if (title.Length == 0) continue;

            var html = entry.Content is TextSyndicationContent tc ? tc.Text : entry.Summary?.Text;
            var plain = _cleaner.ToPlainText(html);
            if (!Passes(def, title, plain)) continue;

            var published = entry.PublishDate;
            if (published == default || published.Year < 2000)
                published = entry.LastUpdatedTime != default ? entry.LastUpdatedTime : now;

            // 不在抓取层做时间截断：Feed 本来就只回最近 N 条，且同时间戳可能有多篇。
            // 幂等交给 ArticleStore 的 (SourceId, ExternalId) + CanonicalUrl 唯一约束。
            var externalId = !string.IsNullOrWhiteSpace(entry.Id)
                ? entry.Id
                : StableHash.OfTitle(title + "|" + url);

            items.Add(new RawItem
            {
                ExternalId = externalId,
                Title = title,
                Url = url,
                PublishedAt = published,
                Html = html,
                Author = entry.Authors.FirstOrDefault()?.Name,
                Score = null // RSS 无分数字段；P1 接 Algolia / Reddit JSON 后补齐
            });
        }

        _log.LogDebug("源 {Source} 返回 {Count} 条候选", def.Id, items.Count);

        return new FetchResult
        {
            SourceId = def.Id,
            Items = items,
            ETag = etag,
            LastModified = lastModified
        };
    }

    private static bool Passes(SourceDefinition def, string title, string plain)
    {
        var hay = (title + " " + plain).ToLowerInvariant();

        if (def.ExcludeKeywords.Length > 0 &&
            def.ExcludeKeywords.Any(k => hay.Contains(k.ToLowerInvariant(), StringComparison.Ordinal)))
            return false;

        if (def.IncludeKeywords.Length == 0) return true;
        return def.IncludeKeywords.Any(k => hay.Contains(k.ToLowerInvariant(), StringComparison.Ordinal));
    }
}
