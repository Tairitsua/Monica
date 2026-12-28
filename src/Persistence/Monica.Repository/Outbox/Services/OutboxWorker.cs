using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Abstractions;
using Monica.Modules;

namespace Monica.Repository.Outbox.Services;

internal sealed class OutboxWorker(
    IOptions<ModuleHostedServiceOption> hostedOptions,
    IServiceScopeFactory scopes,
    ILogger<OutboxWorker> logger,
    TimeProvider time,
    IEnumerable<IOutboxStore> stores)
    : MoBackgroundService(hostedOptions, scopes, logger)
{
    private readonly IOutboxStore[] _stores = stores.DistinctBy(store => store.Storage).ToArray();

    public override string ServiceName => "MonicaOutbox";

    protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        => Task.WhenAll(_stores.SelectMany(store => new[] { DeliverAsync(store, stoppingToken), MaintainAsync(store, stoppingToken) }));

    private async Task DeliverAsync(IOutboxStore store, CancellationToken stoppingToken)
    {
        var options = store.Storage.Options;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wakeup = store.Storage.Signal.Arm();
            var allowWakeup = false;
            try
            {
                var pass = await store.Storage.DrainAsync(options.BatchSize, stoppingToken);
                allowWakeup = pass.Claimed == 0 || pass.Delivered > 0;
                if (pass.ShouldContinue(options.BatchSize))
                {
                    await Task.Yield();
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox scan failed", exception: exception, logLevel: LogLevel.Error);
            }
            if (!allowWakeup)
            {
                await Task.Delay(options.PollInterval, time, stoppingToken);
                continue;
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var poll = Task.Delay(options.PollInterval, time, wait.Token);
            if (await Task.WhenAny(poll, wakeup) == wakeup) await wait.CancelAsync();
        }
    }

    private async Task MaintainAsync(IOutboxStore store, CancellationToken stoppingToken)
    {
        var options = store.Storage.Options;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.CleanupInterval * (0.9 + Random.Shared.NextDouble() * 0.2), time, stoppingToken);
            try
            {
                if (await store.Storage.GetPendingHeadAsync(stoppingToken) is { } head)
                {
                    var age = time.GetUtcNow().UtcDateTime - head;
                    if (age > options.CleanupInterval)
                        RecordState($"{store.StoreName}: first pending outbox message is {age:g} old", logLevel: LogLevel.Warning);
                }
                await store.Storage.CleanupAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox maintenance failed", exception: exception, logLevel: LogLevel.Error);
            }
        }
    }
}
