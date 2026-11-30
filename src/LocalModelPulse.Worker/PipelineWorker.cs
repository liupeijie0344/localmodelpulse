using LocalModelPulse.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LocalModelPulse.Worker;

public sealed class PipelineWorker : BackgroundService
{
    private readonly Pipeline _pipeline;
    private readonly ILogger<PipelineWorker> _log;
    private readonly TimeSpan _interval;

    public PipelineWorker(Pipeline pipeline, ILogger<PipelineWorker> log)
    {
        _pipeline = pipeline;
        _log = log;
        _interval = TimeSpan.FromHours(
            Math.Max(1, AppSettings.Instance.GetInt("Pipeline", "IntervalHours", 6)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("LocalModelPulse 启动，间隔 {Hours:0.##} 小时", _interval.TotalHours);

        await SafeRunAsync(stoppingToken); // 启动即跑一轮，不必等第一个周期

        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await SafeRunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常停机
        }
    }

    private async Task SafeRunAsync(CancellationToken ct)
    {
        try
        {
            await _pipeline.RunOnceAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 正常停机
        }
        catch (Exception ex)
        {
            // 单轮异常不允许杀死宿主，下一轮继续
            _log.LogError(ex, "本轮管道异常，等待下一轮");
        }
    }
}
