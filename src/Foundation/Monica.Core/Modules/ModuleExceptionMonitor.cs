using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.ObservableInstance.Services;

namespace Monica.Modules;

/// <summary>Enables process-local exception evidence independently of UI and log export.</summary>
public static class ModuleExceptionMonitorBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Observes Warning and higher logs carrying an exception, subject to host filters.
        /// The host logger factory owns the provider. No storage, polling or logging sink is required.</summary>
        public ModuleRegistration<ModuleExceptionMonitor, ModuleExceptionMonitorOption> AddExceptionMonitor(
            Action<ModuleExceptionMonitorOption>? configure = null) =>
            builder.AddModule<ModuleExceptionMonitor, ModuleExceptionMonitorOption>(configure);
    }
}

/// <summary>Optional bounded exception capture for the native logging pipeline.</summary>
public sealed class ModuleExceptionMonitor : MonicaModule<ModuleExceptionMonitorOption>
{
    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleExceptionMonitorOption> context)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Option.MaxRetainedPerInstance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Option.MaxInstances);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Option.MaxDetailsPerSecond);
        context.Services.AddSingleton<ExceptionMonitor>();
        context.Services.AddSingleton<IExceptionMonitor>(sp => sp.GetRequiredService<ExceptionMonitor>());
        context.Services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<ExceptionMonitor>());
    }
}

/// <summary>Process-local limits. Replacing the host discards the evidence.</summary>
public sealed class ModuleExceptionMonitorOption : ModuleOptions<ModuleExceptionMonitor>
{
    /// <summary>Maximum recent events retained for each registration, default 10. Clearing does not reset totals.</summary>
    public int MaxRetainedPerInstance { get; set; } = 10;

    /// <summary>Maximum distinct registration windows, default 256, plus one shared unassigned window.
    /// Excess registrations report a gap rather than evicting an active instance's counters.</summary>
    public int MaxInstances { get; set; } = 256;

    /// <summary>Stack extractions per registration per second, default 20. Further events retain metadata.</summary>
    public int MaxDetailsPerSecond { get; set; } = 20;
}
