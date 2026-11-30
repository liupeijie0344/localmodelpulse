using LocalModelPulse.Abstractions;
using LocalModelPulse.Infrastructure;
using Microsoft.EntityFrameworkCore;

var cfg = AppSettings.Instance;
var dbPath = RepoPaths.EnsureDataFile(cfg.Get("Storage", "DbPath", "data/pulse.db"));

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddScoped<IArticleStore, ArticleStore>();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    name = "LocalModelPulse",
    endpoints = new[] { "/articles?take=30", "/sources/health" }
}));

app.MapGet("/articles", async (int? take, IArticleStore store, CancellationToken ct) =>
    Results.Ok(await store.RecentAsync(take ?? 30, ct)));

app.MapGet("/sources/health", async (AppDbContext db, CancellationToken ct) =>
    Results.Ok(await db.Cursors.AsNoTracking()
        .OrderBy(c => c.SourceId)
        .Select(c => new
        {
            c.SourceId,
            c.Health,
            c.ConsecutiveFailures,
            c.LastFetchedAt,
            c.LastSeenPublishedAt
        })
        .ToListAsync(ct)));

app.Run();
