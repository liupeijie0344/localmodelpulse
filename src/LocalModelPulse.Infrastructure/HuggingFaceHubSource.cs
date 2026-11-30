using System.Net;
using System.Text.Json;
using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Infrastructure;

/// <summary>
/// Hugging Face Hub 的 models/datasets/spaces JSON API 源。
/// 走与 RSS 相同的 FetchCursor 条件请求和 RawItem 管道，但不需要 XML 解析。
/// </summary>
public sealed class HuggingFaceHubSource : IFeedSource
{
    private readonly IHttpClientFactory _http;
    private readonly ILogger<HuggingFaceHubSource> _log;
    private readonly string _userAgent;

    public HuggingFaceHubSource(
        IHttpClientFactory http,
        ILogger<HuggingFaceHubSource> log,
        string userAgent = "LocalModelPulse/1.0")
    {
        _http = http;
        _log = log;
        _userAgent = userAgent;
    }

    public async Task<FetchResult> FetchAsync(SourceDefinition def, FetchCursor cursor, CancellationToken ct)
    {
        var client = _http.CreateClient("feeds");

        using var req = new HttpRequestMessage(HttpMethod.Get, def.Url);
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");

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
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            _log.LogWarning("HF Hub 源 {Source} 返回非数组 JSON，已跳过", def.Id);
            return new FetchResult { SourceId = def.Id, ETag = etag, LastModified = lastModified };
        }

        var now = DateTimeOffset.UtcNow;
        var items = new List<RawItem>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (TryMap(def, element, now, out var item)) items.Add(item!);
        }

        _log.LogDebug("HF Hub 源 {Source} 返回 {Count} 条候选", def.Id, items.Count);
        return new FetchResult
        {
            SourceId = def.Id,
            Items = items,
            ETag = etag,
            LastModified = lastModified
        };
    }

    private static bool TryMap(SourceDefinition def, JsonElement el, DateTimeOffset now, out RawItem? item)
    {
        item = null;

        if (!el.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return false;
        var id = idEl.GetString();
        if (string.IsNullOrWhiteSpace(id) || SourceFilter.IsNoisyModelId(id)) return false;
        if (IsGated(el)) return false;

        var tags = ReadTags(el);
        var pipeline = ReadString(el, "pipeline_tag");
        var library = ReadString(el, "library_name");
        var downloads = ReadLong(el, "downloads");
        var likes = ReadLong(el, "likes");
        var trending = ReadLong(el, "trendingScore");

        // 标题保留模型 ID（对读者最有信息量），正文用元数据拼成可富化的文本。
        // 这里不额外抓 README：limit 30 时会多出 30 次请求，容易触发 Hub 速率限制。
        var title = $"{id} · 模型发布";
        var plain = BuildPlainText(id, tags, pipeline, library, downloads, likes, trending);
        if (!SourceFilter.Passes(def, title, plain)) return false;

        var published = ParseDate(el, "createdAt") ?? ParseDate(el, "lastModified") ?? now;

        item = new RawItem
        {
            ExternalId = id,
            Title = title,
            Url = BuildPermalink(def.Url, id),
            PublishedAt = published,
            Html = plain,
            Author = id.Split('/')[0],
            Score = trending > int.MaxValue ? int.MaxValue : (int)trending
        };
        return true;
    }

    private static string BuildPlainText(
        string id,
        string[] tags,
        string? pipeline,
        string? library,
        long downloads,
        long likes,
        long trending)
    {
        var parts = new List<string> { "模型发布", "model release", id };
        if (!string.IsNullOrWhiteSpace(pipeline)) parts.Add(pipeline);
        if (!string.IsNullOrWhiteSpace(library)) parts.Add(library);
        parts.AddRange(tags);
        parts.Add($"下载 {downloads}");
        parts.Add($"喜欢 {likes}");
        parts.Add($"热度 {trending}");
        return string.Join(" ", parts);
    }

    private static string BuildPermalink(string apiUrl, string id)
    {
        if (apiUrl.Contains("/api/datasets", StringComparison.OrdinalIgnoreCase))
            return $"https://huggingface.co/datasets/{id}";
        if (apiUrl.Contains("/api/spaces", StringComparison.OrdinalIgnoreCase))
            return $"https://huggingface.co/spaces/{id}";
        return $"https://huggingface.co/{id}";
    }

    private static bool IsGated(JsonElement el)
    {
        if (!el.TryGetProperty("gated", out var gated)) return false;
        return gated.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(gated.GetString()) &&
                                    !gated.GetString()!.Equals("false", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static string[] ReadTags(JsonElement el)
    {
        if (!el.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Array) return [];
        return tags.EnumerateArray()
            .Where(t => t.ValueKind == JsonValueKind.String)
            .Select(t => t.GetString()!)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
    }

    private static string? ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long ReadLong(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), out var n) => n,
            _ => 0
        };
    }

    private static DateTimeOffset? ParseDate(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        return DateTimeOffset.TryParse(v.GetString(), out var d) ? d : null;
    }
}
