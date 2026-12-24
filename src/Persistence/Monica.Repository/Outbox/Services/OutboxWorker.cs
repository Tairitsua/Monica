using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Modules;

namespace Monica.Repository.Outbox.Services;

internal sealed class OutboxWorker(
    IObservableInstanceRegistry registry,
    IOptions<ModuleHostedServiceOption> hostedOptions,
    IServiceScopeFactory scopes,
    ILogger<OutboxWorker> logger,
    TimeProvider time,
    IEnumerable<IOutboxStore> stores)
    : MoBackgroundService(registry, hostedOptions, scopes, logger)
{
    private readonly IOutboxStore[][] _groups = stores.GroupBy(store => store.Storage)
        .Select(group => group.ToArray()).ToArray();

    public override string ServiceName => "MonicaOutbox";

    protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        => Task.WhenAll(_groups.SelectMany(group => new[] { DeliverAsync(group, stoppingToken), MaintainAsync(group, stoppingToken) }));

    private static IOutboxStore? Available(IOutboxStore[] group)
        => group.FirstOrDefault(writer => !writer.Admission.IsQuarantined);

    private async Task DeliverAsync(IOutboxStore[] group, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested && Available(group) is { } store)
        {
            var options = store.Storage.Options;
            try
            {
                var pass = await store.Storage.DrainAsync(store.Admission, options.BatchSize, stoppingToken);
                if (pass.ShouldContinue(options.BatchSize))
                {
                    await Task.Yield();
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Monica.Core.ApplicationRoles.RoleUnavailableException) when (store.Admission.IsQuarantined) { continue; }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox scan failed", exception: exception, logLevel: LogLevel.Error);
            }
            await Task.WhenAny(Task.Delay(options.PollInterval, time, stoppingToken), store.Admission.QuarantineStarted);
        }
    }

    private async Task MaintainAsync(IOutboxStore[] group, CancellationToken stoppingToken)
    {
        var options = group[0].Storage.Options;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.CleanupInterval * (0.9 + Random.Shared.NextDouble() * 0.2), time, stoppingToken);
            if (Available(group) is not { } store) return;
            try
            {
                if (await store.Storage.GetPendingHeadAsync(stoppingToken) is { } head)
                {
                    var age = time.GetUtcNow().UtcDateTime - head;
                    if (age > options.CleanupInterval)
                        RecordState($"{store.StoreName}: first pending outbox message is {age:g} old", logLevel: LogLevel.Warning);
                }
                await store.Storage.CleanupAsync(store.Admission, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Monica.Core.ApplicationRoles.RoleUnavailableException) when (store.Admission.IsQuarantined) { }
            catch (Exception exception)
            {
                RecordState($"{store.StoreName}: outbox maintenance failed", exception: exception, logLevel: LogLevel.Error);
            }
        }
    }
}
