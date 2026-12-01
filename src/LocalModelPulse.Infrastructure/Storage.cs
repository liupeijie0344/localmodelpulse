using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using Microsoft.EntityFrameworkCore;

namespace LocalModelPulse.Infrastructure;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Article> Articles => Set<Article>();
    public DbSet<FetchCursor> Cursors => Set<FetchCursor>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Article>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SourceId, x.ExternalId }).IsUnique();
            // 跨源同一篇文章（HF Blog / Reddit / HN 同时转发）靠这一层合并
            e.HasIndex(x => x.CanonicalUrl).IsUnique();
            e.HasIndex(x => x.PublishedAt);
            e.Property(x => x.Title).IsRequired();
            e.Property(x => x.Tags).HasDefaultValue("[]");
        });

        b.Entity<FetchCursor>(e => e.HasKey(x => x.SourceId));
    }
}

public sealed class ArticleStore : IArticleStore
{
    private readonly AppDbContext _db;

    public ArticleStore(AppDbContext db) => _db = db;

    public Task<bool> ExistsAsync(string canonicalUrl, string sourceId, string externalId, CancellationToken ct)
        => _db.Articles.AsNoTracking().AnyAsync(
            a => a.CanonicalUrl == canonicalUrl
              || (a.SourceId == sourceId && a.ExternalId == externalId), ct);

    public async Task<bool> TryAddAsync(Article article, CancellationToken ct)
    {
        var exists = await ExistsAsync(article.CanonicalUrl, article.SourceId, article.ExternalId, ct);
        if (exists) return false;

        _db.Articles.Add(article);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // 并发源撞了唯一索引：视为已存在，不抛给管道
            return false;
        }
    }

    public async Task<IReadOnlyList<Article>> NeedChineseSummaryAsync(int take, CancellationToken ct)
    {
        // 与 RecentAsync 同理：SQLite 不支持对 DateTimeOffset 直接 ORDER BY，先取回再排。
        var all = await _db.Articles.AsNoTracking().ToListAsync(ct);
        return all.Where(a => !ChineseText.ContainsChinese(a.Summary))
            .OrderByDescending(a => a.PublishedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToList();
    }

    public async Task<bool> SaveEnrichmentAsync(Article article, CancellationToken ct)
    {
        var entity = await _db.Articles.FindAsync(new object[] { article.Id }, ct);
        if (entity is null) return false;

        entity.Summary = article.Summary;
        entity.Kind = article.Kind;
        entity.Tags = article.Tags;
        entity.Score = article.Score;
        entity.EnrichedBy = article.EnrichedBy;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<FetchCursor> GetCursorAsync(string sourceId, CancellationToken ct)
    {
        return await _db.Cursors.AsNoTracking().FirstOrDefaultAsync(c => c.SourceId == sourceId, ct)
               ?? new FetchCursor { SourceId = sourceId };
    }

    public async Task SaveCursorAsync(FetchCursor cursor, CancellationToken ct)
    {
        var tracked = await _db.Cursors.FindAsync(new object[] { cursor.SourceId }, ct);
        if (tracked is null)
        {
            _db.Cursors.Add(cursor);
        }
        else
        {
            tracked.ETag = cursor.ETag;
            tracked.LastModified = cursor.LastModified;
            tracked.LastSeenPublishedAt = cursor.LastSeenPublishedAt;
            tracked.LastFetchedAt = cursor.LastFetchedAt;
            tracked.ConsecutiveFailures = cursor.ConsecutiveFailures;
            tracked.Health = cursor.Health;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Article>> RecentAsync(int take, CancellationToken ct)
    {
        // SQLite provider 不支持在 ORDER BY 里直接排 DateTimeOffset（会抛异常）。
        // 文章量有限，先取回再按发布时间客户端排序，取前 N 条。
        var all = await _db.Articles.AsNoTracking().ToListAsync(ct);
        return all.OrderByDescending(a => a.PublishedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToList();
    }

    public async Task<IReadOnlyList<FetchCursor>> HealthAsync(CancellationToken ct)
        => await _db.Cursors.AsNoTracking()
            .OrderBy(c => c.SourceId)
            .ToListAsync(ct);
}
