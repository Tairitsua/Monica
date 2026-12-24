# Monica hosted services

Use `MoBackgroundService` for a long-running worker with observable state, heartbeats and scoped execution. Declare `ModuleHostedService` as a dependency in the owning module. Register the worker as a hosted service and each bounded operation as a scoped work item.

```csharp
public override void Describe(ModuleDescriptor module)
    => module.Require<ModuleHostedService>();

public override void ConfigureServices(ModuleContext<ModuleExampleOption> context)
{
    context.Services.AddScoped<MonitorCycle>();
    context.Services.AddHostedService<BackgroundServiceMonitor>();
}
```

## `MoBackgroundService`

Implement `MonitorCycle` as `IHostedServiceWorkItem` with `Task ExecuteAsync(CancellationToken cancellationToken)`. Inject scoped dependencies such as repositories into that class. Keep only singleton-compatible dependencies on the worker.

```csharp
public sealed class BackgroundServiceMonitor(
    IOptions<ModuleHostedServiceOption> options,
    IServiceScopeFactory scopes,
    ILogger<BackgroundServiceMonitor> logger)
    : MoBackgroundService(options, scopes, logger)
{
    protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await ExecuteWorkItemAsync<MonitorCycle>(stoppingToken);
            RecordState("Monitor cycle completed", logLevel: LogLevel.Information);
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
```

Each `ExecuteWorkItemAsync` call resolves the work item and execution pipeline in a fresh async scope and disposes it before returning. Keep queue waits and delays outside that scope. Use the typed input/result overload for `IHostedServiceWorkItem<TInput,TResult>`. You can resolve a registered interface. Place attributes such as `ExecutionTransaction` on the concrete execution method.

Let unexpected failures and cancellation reach the base class. It records runtime faults on this instance. Unhandled startup failures abort startup. Shutdown cancellation ends quietly. See `$monica-infra-hosting` → `references/hosted-services.md#fault-handling-transactions-and-shutdown-diagnostics` for policy and transaction defaults.

### State and lifecycle

- Override `OnStartingAsync` and `OnStartedAsync` for startup. The host schedules the loop before `OnStartedAsync`. Await an explicit readiness signal there if startup depends on the loop.
- Use `RecordState` to report a lifecycle change and write one structured log. Include the exception when diagnostics need it. Record a final state before a finite loop returns. A normal return preserves that state.
- `ServiceName` defaults to the concrete type name. Override it, `ServiceKey` or `ServiceGroupId` to distinguish related workers. Customize `OnHeartbeatAsync` for periodic health work.
- Use `OnStoppingAsync` and `OnStoppedAsync` for teardown. Honor cancellation in loops and heartbeat work. Await `StopAsync` before disposal.
- Host internals can read `RuntimeInfo` on the registered worker. Use `{InstanceId}` with `RuntimeInfo.InstanceId` when logging a handled exception. UI and operator callers use the scoped `ObservableInstanceFacade`.

## `CoordinatedLeaderService`

For work restricted to the elected instance, require `ModuleServiceDiscovery` and configure membership storage and leadership in the host. Derive the worker from `CoordinatedLeaderService` in `Monica.ServiceDiscovery`. It waits for registration unless `SkipRegistrationWait` is enabled. Pass the host's `TimeProvider` to the optional constructor argument when retry timing uses a custom clock.

Implement the required `OnBecameLeaderAsync` and register a scoped `CleanupCycle` work item as above. These overrides run one bounded cleanup per interval.

```csharp
protected override Task OnBecameLeaderAsync(CancellationToken leaderToken)
{
    RecordState("Cleanup service became leader", logLevel: LogLevel.Information);
    return Task.CompletedTask;
}

protected override async Task LeaderExecuteBackgroundAsync(CancellationToken leaderToken)
{
    while (!leaderToken.IsCancellationRequested)
    {
        await ExecuteWorkItemAsync<CleanupCycle>(leaderToken);
        await Task.Delay(TimeSpan.FromHours(1), leaderToken);
    }
}
```

Honor the attempt token throughout. Initialization and background work can retry in the same leadership term, so make initialization repeatable. Release attempt-owned resources in `OnLeaderLostAsync(LeaderLostReason reason)`, including after `WorkFailed`. Cleanup failure faults the worker. Cancellation cannot fence an external effect. See `$monica-infra-coordination` → `references/service-discovery.md#leadership-authority-and-lifetime`.
