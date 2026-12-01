using LocalModelPulse.Abstractions;
using LocalModelPulse.Domain;
using LocalModelPulse.Infrastructure;
using LocalModelPulse.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Desktop;

/// <summary>
/// 桌面程序的运行时：把 Worker 的依赖注入与 Pipeline 原样搬进来，
/// 额外提供内置 Minimal API（默认关闭，可在窗体里开启）。
/// </summary>
public sealed class AppRuntime : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private WebApplication? _api;
    private readonly int _apiPort;
    private CancellationTokenSource? _schedulerCts;
    private Task? _schedulerTask;

    public event Action<string>? Log;
    public event Action? StateChanged;
    /// <summary>数据可能变化（抓取完成/失败）时通知 UI 重新读取，不必手动点刷新。</summary>
    public event Action? DataChanged;

    private readonly List<string> _startupLog = [];
    public IReadOnlyList<string> StartupLog => _startupLog;

    public string DbPath { get; }
    public string SourcesFile { get; }
    public string Provider { get; }
    public string Model { get; }
    public int IntervalHours { get; }
    public int FeedTimeoutSeconds { get; }
    public int EnrichTimeoutSeconds { get; }
    public int SourceCount { get; }
    public bool SchedulerRunning => _schedulerTask is { IsCompleted: false };
    public bool ApiRunning => _api is not null;
    public int ApiPort => _apiPort;

    public AppRuntime()
    {
        var cfg = AppSettings.Instance;
        // 用户级设置（%APPDATA%，含密钥）优先于仓库内 config
        var user = UserSettings.Load();

        DbPath = RepoPaths.EnsureDataFile(cfg.Get("Storage", "DbPath", "data/pulse.db"));
        SourcesFile = RepoPaths.Resolve(cfg.Get("Pipeline", "SourcesFile", "config/sources.yaml"));
        Provider = user?.Provider ?? cfg.Get("Enrichment", "Provider", "ollama");
        Model = user?.Model ?? cfg.Get("Enrichment", "Model", "dsv4");
        IntervalHours = Math.Max(1, user?.IntervalHours ?? cfg.GetInt("Pipeline", "IntervalHours", 6));
        _apiPort = Math.Clamp(user?.ApiPort ?? cfg.GetInt("Api", "Port", 5000), 1, 65535);

        var maxConcurrency = Math.Max(1, cfg.GetInt("Pipeline", "MaxConcurrency", 4));
        var bodyLimit = Math.Max(500, cfg.GetInt("Pipeline", "BodyLimit", 4000));
        // 旧版 settings.json 没有 SettingsVersion，且写死了 40/20 秒旧默认值；
        // 升级后优先用 config 的新默认值，只有 v2+ 的用户显式设置才覆盖。
        var migrated = user is { SettingsVersion: >= 2 };
        var httpTimeout = Math.Max(5, migrated
            ? user!.FeedTimeoutSeconds
            : cfg.GetInt("Http", "TimeoutSeconds", 45));
        var userAgent = cfg.Get("Http", "UserAgent", "LocalModelPulse/1.0");
        var baseUrl = user?.BaseUrl ?? cfg.Get("Enrichment", "BaseUrl", "http://192.168.24.32:8080");
        var apiKey = user?.ApiKey ?? cfg.Get("Enrichment", "ApiKey", "");
        var enrichEnabled = cfg.GetBool("Enrichment", "Enabled", true);
        var enrichTimeout = Math.Max(5, migrated
            ? user!.TimeoutSeconds
            : cfg.GetInt("Enrichment", "TimeoutSeconds", 90));
        FeedTimeoutSeconds = httpTimeout;
        EnrichTimeoutSeconds = enrichTimeout;

        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            // 框架内部日志降噪：EF Core 的 SQL 语句、HttpClient 的请求生命周期都是 Information 级，
            // 会把业务日志淹没。这些分类只保留 Warning 及以上（出错仍会显示）。
            b.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
            b.AddFilter("System.Net.Http", LogLevel.Warning);
            b.AddFilter("Microsoft.Extensions.Http", LogLevel.Warning);
            b.AddProvider(new UiLogProvider(OnLog));
        });
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={DbPath}"));
        services.AddHttpClient("feeds", c => c.Timeout = TimeSpan.FromSeconds(httpTimeout));
        services.AddHttpClient("ollama", c => c.Timeout = TimeSpan.FromSeconds(enrichTimeout + 5));
        services.AddHttpClient("llm", c => c.Timeout = TimeSpan.FromSeconds(enrichTimeout + 5));
        services.AddSingleton<IHtmlCleaner, AngleSharpHtmlCleaner>();
        services.AddSingleton<ISourceLoader, YamlSourceLoader>();
        services.AddSingleton<RuleBasedEnricher>();
        services.AddSingleton<IEnricher>(sp =>
        {
            if (!enrichEnabled) return sp.GetRequiredService<RuleBasedEnricher>();
            var fallback = sp.GetRequiredService<RuleBasedEnricher>();
            return Provider.Equals("openai", StringComparison.OrdinalIgnoreCase)
                ? new OpenAiCompatibleEnricher(
                    sp.GetRequiredService<IHttpClientFactory>(), fallback,
                    sp.GetRequiredService<ILogger<OpenAiCompatibleEnricher>>(),
                    baseUrl, Model, apiKey, enrichTimeout)
                : new OllamaEnricher(
                    sp.GetRequiredService<IHttpClientFactory>(), fallback,
                    sp.GetRequiredService<ILogger<OllamaEnricher>>(),
                    baseUrl, Model, enrichTimeout);
        });
        services.AddScoped<IArticleStore, ArticleStore>();
        services.AddSingleton(new PipelineOptions(SourcesFile, userAgent, maxConcurrency, bodyLimit));
        services.AddSingleton<Pipeline>();

        _services = services.BuildServiceProvider();

        using (var scope = _services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<AppDbContext>().Database.EnsureCreated();
            SourceCount = sp.GetRequiredService<ISourceLoader>().Load(SourcesFile).Count;
        }

        // 构造函数阶段 UI 还没订阅 Log，先缓存，Load 时回放，避免用户看不到关键诊断。
        LogLine($"就绪：{Provider} / {Model}");
        LogLine($"数据库：{DbPath}");
        LogLine(SourceCount > 0
            ? $"信源配置：{SourcesFile}（{SourceCount} 个）"
            : $"警告：{SourcesFile} 未读到任何信源，请检查文件是否存在");
    }

    private void LogLine(string message)
    {
        _startupLog.Add(message);
        Log?.Invoke(message);
    }

    private void OnLog(string message) => Log?.Invoke(message);

    private void RaiseState() => StateChanged?.Invoke();

    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        // 单飞：定时与手动「立即抓取」可能同时触发，不能让同一批信源并发跑两轮，
        // 否则会看到同一源两次失败/两次「新增 0」，还会把 LLM 请求量翻倍。
        if (!await _runGate.WaitAsync(0, ct))
        {
            Log?.Invoke("已有一轮抓取在进行中，跳过本次触发");
            return;
        }

        Log?.Invoke("=== 开始抓取 ===");
        try
        {
            using var scope = _services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<Pipeline>().RunOnceAsync(ct);
            Log?.Invoke("=== 抓取完成 ===");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log?.Invoke("抓取已取消");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"抓取失败：{ex.Message}");
        }
        finally
        {
            _runGate.Release();
            DataChanged?.Invoke();
        }
    }

    public void StartScheduler()
    {
        if (SchedulerRunning) return;
        _schedulerCts = new CancellationTokenSource();
        var ct = _schedulerCts.Token;
        _schedulerTask = Task.Run(async () =>
        {
            Log?.Invoke($"定时抓取已启动，每 {IntervalHours} 小时一轮");
            await RunOnceAsync(ct); // 启动即跑一轮
            using var timer = new PeriodicTimer(TimeSpan.FromHours(IntervalHours));
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                    await RunOnceAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            Log?.Invoke("定时抓取已停止");
            RaiseState();
        });
        RaiseState();
    }

    public void StopScheduler()
    {
        _schedulerCts?.Cancel();
        RaiseState();
    }

    public async Task<int> ArticleCountAsync(CancellationToken ct = default)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Articles.CountAsync(ct);
    }

    public async Task<IReadOnlyList<Article>> RecentArticlesAsync(int take, CancellationToken ct = default)
    {
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IArticleStore>().RecentAsync(take, ct);
    }

    /// <summary>对摘要缺失/非中文的文章重跑 LLM，补齐中文简述。返回成功数量。</summary>
    public async Task<int> BackfillChineseSummariesAsync(int take, CancellationToken ct = default)
    {
        if (!await _runGate.WaitAsync(0, ct))
        {
            Log?.Invoke("已有任务在进行中，跳过补简述");
            return 0;
        }

        Log?.Invoke("=== 开始补中文简述 ===");
        try
        {
            using var scope = _services.CreateScope();
            var sp = scope.ServiceProvider;
            var store = sp.GetRequiredService<IArticleStore>();
            var enricher = sp.GetRequiredService<IEnricher>();
            var cleaner = sp.GetRequiredService<IHtmlCleaner>();

            var targets = await store.NeedChineseSummaryAsync(take, ct);
            if (targets.Count == 0)
            {
                Log?.Invoke("没有需要补中文简述的文章");
                return 0;
            }

            var updated = 0;
            foreach (var article in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var plain = ChineseText.Clip(article.Summary, 1000);
                    var e = await enricher.EnrichAsync(article, plain, ct);
                    if (!ChineseText.ContainsChinese(e.Summary)) continue;

                    article.Summary = e.Summary;
                    article.Kind = e.Kind;
                    article.Tags = System.Text.Json.JsonSerializer.Serialize(e.Tags);
                    article.Score = e.Score;
                    article.EnrichedBy = e.By;
                    if (await store.SaveEnrichmentAsync(article, ct)) updated++;
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"补简述失败（{ChineseText.Clip(article.Title, 40)}）：{ex.Message}");
                }
            }

            Log?.Invoke($"=== 补简述完成：{updated}/{targets.Count} 篇 ===");
            return updated;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log?.Invoke("补简述已取消");
            return 0;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"补简述失败：{ex.Message}");
            return 0;
        }
        finally
        {
            _runGate.Release();
            DataChanged?.Invoke();
        }
    }

    public async Task<IReadOnlyList<FetchCursor>> HealthAsync(CancellationToken ct = default)
    {
        using var scope = _services.CreateScope();
        var sp = scope.ServiceProvider;

        var cursors = await sp.GetRequiredService<IArticleStore>().HealthAsync(ct);
        var byId = cursors.ToDictionary(c => c.SourceId, StringComparer.OrdinalIgnoreCase);

        // 信源列表不应依赖「是否已经抓取过」：把 sources.yaml 里配置的源都显示出来，
        // 未抓取的用默认健康状态 + 空时间，用户一眼能看出哪些源还没跑。
        foreach (var def in sp.GetRequiredService<ISourceLoader>().Load(SourcesFile))
        {
            if (byId.ContainsKey(def.Id)) continue;
            byId[def.Id] = new FetchCursor
            {
                SourceId = def.Id,
                Health = SourceHealth.Healthy,
                LastFetchedAt = DateTimeOffset.MinValue
            };
        }

        return byId.Values
            .OrderBy(c => c.SourceId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task StartApiAsync()
    {
        if (_api is not null) return;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://localhost:{_apiPort}");
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={DbPath}"));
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
            Results.Ok(await db.Cursors.AsNoTracking().OrderBy(c => c.SourceId)
                .Select(c => new
                {
                    c.SourceId, c.Health, c.ConsecutiveFailures,
                    c.LastFetchedAt, c.LastSeenPublishedAt
                }).ToListAsync(ct)));

        await app.StartAsync();
        _api = app;
        Log?.Invoke($"内置 API 已启动：http://localhost:{_apiPort}");
        RaiseState();
    }

    public async Task StopApiAsync()
    {
        if (_api is null) return;
        var old = _api;
        _api = null;
        await old.StopAsync();
        await old.DisposeAsync();
        Log?.Invoke("内置 API 已停止");
        RaiseState();
    }

    public void Dispose()
    {
        _schedulerCts?.Cancel();
        _api?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _runGate.Dispose();
        _services.Dispose();
    }

    private sealed class UiLogProvider : ILoggerProvider
    {
        private readonly Action<string> _sink;
        public UiLogProvider(Action<string> sink) => _sink = sink;
        public ILogger CreateLogger(string categoryName) => new UiLogger(_sink);
        public void Dispose() { }

        private sealed class UiLogger : ILogger
        {
            private readonly Action<string> _sink;
            public UiLogger(Action<string> sink) => _sink = sink;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var text = formatter(state, exception);
                // 日志过滤器会丢掉 exception 对象，这里把异常类型/消息拼进文本，
                // 否则「LLM 富化不可用，回退规则打分」看不到超时/HTTP 状态码等真正原因。
                if (exception is not null)
                    text += $" | {exception.GetType().Name}: {exception.Message.Replace(Environment.NewLine, " ")}";
                _sink(text);
            }
        }
    }
}
