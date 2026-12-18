using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.StateStore.Abstractions;

namespace Monica.StateStore.TaskProgress;

internal sealed class TaskProgressService(
    [FromKeyedServices(nameof(ModuleTaskProgress))] IStateStore store,
    IOptions<ModuleTaskProgressOption> options,
    ILogger<ProgressRun> logger) : ITaskProgressService
{
    public async Task<ProgressRun> StartAsync(Guid? runId = null, CancellationToken cancellationToken = default)
    {
        var id = runId ?? Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var initial = new ProgressSnapshot(id, 1, now, now, default, null);
        var key = Key(id);
        var retention = options.Value.Retention;
        if (!await store.TrySaveStateIfNotExistsAsync(key, initial, cancellationToken, retention))
            throw new InvalidOperationException($"Progress run '{id}' already exists.");

        return new ProgressRun(initial, store, key, retention, logger);
    }

    public Task<ProgressSnapshot?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
        => store.GetStateAsync<ProgressSnapshot>(Key(runId), cancellationToken);

    private static string Key(Guid id) => $"TaskProgress:{id:N}";
}
