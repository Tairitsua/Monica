using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.StateStore.Abstractions;
using Monica.StateStore.TaskProgress;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>Registers execution progress tracking.</summary>
public static class ModuleTaskProgressBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Tracks executions in memory by default. Select distributed storage to share snapshots.
        /// The execution owner supplies cancellation separately.
        /// </summary>
        public ModuleRegistration<ModuleTaskProgress, ModuleTaskProgressOption> AddTaskProgress(Action<ModuleTaskProgressOption>? action = null)
        {
            return builder.AddModule<ModuleTaskProgress, ModuleTaskProgressOption>(action);
        }
    }
}

/// <summary>Registers the snapshot store and progress service.</summary>
public class ModuleTaskProgress : MonicaModule<ModuleTaskProgressOption>
{
    /// <inheritdoc />
    public override void ValidateOptions(ModuleTaskProgressOption options, string? profileName)
    {
        if (options.Retention < TimeSpan.FromMilliseconds(1))
            throw new InvalidOperationException("Task progress retention must be at least one millisecond.");

        if (!Enum.IsDefined(options.StorageMode))
        {
            throw new InvalidOperationException(
                $"Unsupported {nameof(TaskProgressStorageMode)} value '{options.StorageMode}'.");
        }
    }

    public override void ConfigureServices(ModuleContext<ModuleTaskProgressOption> context)
    {
        var services = context.Services;
        switch (Option.StorageMode)
        {
            case TaskProgressStorageMode.Memory:
                services.AddKeyedSingleton<IStateStore>(nameof(ModuleTaskProgress), static (provider, _) =>
                    provider.GetRequiredService<IMemoryStateStore>());
                break;
            case TaskProgressStorageMode.Distributed:
                services.AddKeyedSingleton<IStateStore>(nameof(ModuleTaskProgress), static (provider, _) =>
                    provider.GetRequiredService<IDistributedStateStore>());
                break;
            default:
                throw new InvalidOperationException("Task progress storage validation did not run.");
        }

        services.AddSingleton<ITaskProgressService, TaskProgressService>();
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleStateStore>();
    }

    /// <inheritdoc />
    public override void DeclareContracts(ModuleContractDescriptor<ModuleTaskProgressOption> contracts)
    {
        if (contracts.Options.StorageMode == TaskProgressStorageMode.Memory)
        {
            contracts.RequireService<IMemoryStateStore>();
            return;
        }

        contracts.RequireService<IDistributedStateStore>();
    }
}

/// <summary>
/// Configures task-progress provider features.
/// </summary>
public static class ModuleTaskProgressRegistrationExtensions
{
    /// <summary>
    /// Stores snapshots inside the current process. This is the default mode.
    /// </summary>
    /// <param name="module">The TaskProgress registration being configured.</param>
    /// <returns>The same host-bound registration.</returns>
    public static ModuleRegistration<ModuleTaskProgress, ModuleTaskProgressOption> UseMemoryStorage(
        this ModuleRegistration<ModuleTaskProgress, ModuleTaskProgressOption> module)
    {
        return module.Configure(options => options.StorageMode = TaskProgressStorageMode.Memory);
    }

    /// <summary>
    /// Stores snapshots through the host's distributed StateStore provider, which must be configured.
    /// </summary>
    /// <param name="module">The TaskProgress registration being configured.</param>
    /// <returns>The same host-bound registration.</returns>
    public static ModuleRegistration<ModuleTaskProgress, ModuleTaskProgressOption> UseDistributedStorage(
        this ModuleRegistration<ModuleTaskProgress, ModuleTaskProgressOption> module)
    {
        return module
            .Require<ModuleStateStore, ModuleStateStoreOption>(static store =>
                store.RequireFeature(ModuleStateStore.DISTRIBUTED_PROVIDER_FEATURE))
            .Configure(options => options.StorageMode = TaskProgressStorageMode.Distributed);
    }
}

/// <summary>
/// Configures snapshot storage for all progress runs in this host.
/// </summary>
public class ModuleTaskProgressOption : ModuleOptions<ModuleTaskProgress>
{
    /// <summary>Defaults to memory. Use distributed storage for cross-host readers.</summary>
    public TaskProgressStorageMode StorageMode { get; internal set; } = TaskProgressStorageMode.Memory;

    /// <summary>
    /// Retention after each successful write. Defaults to 30 minutes, with a minimum of one millisecond.
    /// A silent run may expire until it publishes again. Choose a duration longer than expected quiet periods.
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromMinutes(30);
}

/// <summary>Defines where progress snapshots are stored.</summary>
public enum TaskProgressStorageMode
{
    /// <summary>Keeps snapshots inside the current process.</summary>
    Memory,

    /// <summary>Persists snapshots through the distributed StateStore provider.</summary>
    Distributed
}
