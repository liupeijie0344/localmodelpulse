using LocalModelPulse.Abstractions;
using LocalModelPulse.Infrastructure;
using LocalModelPulse.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var cfg = AppSettings.Instance;

var dbPath = RepoPaths.EnsureDataFile(cfg.Get("Storage", "DbPath", "data/pulse.db"));
var sourcesFile = RepoPaths.Resolve(cfg.Get("Pipeline", "SourcesFile", "config/sources.yaml"));
var maxConcurrency = Math.Max(1, cfg.GetInt("Pipeline", "MaxConcurrency", 4));
var bodyLimit = Math.Max(500, cfg.GetInt("Pipeline", "BodyLimit", 4000));
var httpTimeout = Math.Max(5, cfg.GetInt("Http", "TimeoutSeconds", 20));
var userAgent = cfg.Get("Http", "UserAgent", "LocalModelPulse/1.0");

var enrichEnabled = cfg.GetBool("Enrichment", "Enabled", false);
var ollamaBase = cfg.Get("Enrichment", "BaseUrl", "http://localhost:11434");
var ollamaModel = cfg.Get("Enrichment", "Model", "qwen3:8b");
var enrichTimeout = Math.Max(5, cfg.GetInt("Enrichment", "TimeoutSeconds", 25));

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);

builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddHttpClient("feeds", c => c.Timeout = TimeSpan.FromSeconds(httpTimeout));
builder.Services.AddHttpClient("ollama", c => c.Timeout = TimeSpan.FromSeconds(enrichTimeout + 5));

builder.Services.AddSingleton<IHtmlCleaner, AngleSharpHtmlCleaner>();
builder.Services.AddSingleton<ISourceLoader, YamlSourceLoader>();
builder.Services.AddSingleton<RuleBasedEnricher>();

builder.Services.AddSingleton<IEnricher>(sp => enrichEnabled
    ? new OllamaEnricher(
        sp.GetRequiredService<IHttpClientFactory>(),
        sp.GetRequiredService<RuleBasedEnricher>(),
        sp.GetRequiredService<ILogger<OllamaEnricher>>(),
        ollamaBase, ollamaModel, enrichTimeout)
    : sp.GetRequiredService<RuleBasedEnricher>());

builder.Services.AddScoped<IArticleStore, ArticleStore>();
builder.Services.AddSingleton(new PipelineOptions(sourcesFile, userAgent, maxConcurrency, bodyLimit));
builder.Services.AddSingleton<Pipeline>();
builder.Services.AddHostedService<PipelineWorker>();

var host = builder.Build();

using (var scope = host.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<AppDbContext>()
        .Database.EnsureCreatedAsync();
}

// --once：手动跑一轮就退出，方便本地调试与 CI 定时调用
if (args.Contains("--once", StringComparer.OrdinalIgnoreCase))
{
    await host.Services.GetRequiredService<Pipeline>().RunOnceAsync(CancellationToken.None);
    return;
}

await host.RunAsync();
