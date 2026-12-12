using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Modules;

namespace Test.Monica.ApplicationModel;

internal sealed class FailingStartupService(IObservableInstanceRegistry registry, IOptions<ModuleHostedServiceOption> options,
    IServiceScopeFactory scopes, ILogger<FailingStartupService> logger) : MoHostedService(registry, options, scopes, logger)
{
    protected override Task OnStartingAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("startup diagnostic fixture");
}

[RoleCriticalResource]
internal sealed class CriticalBackgroundService(
    IObservableInstanceRegistry registry, IOptions<ModuleHostedServiceOption> options,
    IServiceScopeFactory scopes, ILogger<CriticalBackgroundService> logger) : MoBackgroundService(registry, options, scopes, logger)
{
    internal TaskCompletionSource Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
    {
        await Exit.Task.WaitAsync(stoppingToken);
        throw new InvalidOperationException("background diagnostic fixture");
    }

    protected override Task OnStoppingAsync(CancellationToken cancellationToken)
    {
        // Observe cancellation before the base stop path can cancel the loop token.
        return Exit.TrySetCanceled() ? ExecuteTask!.WaitAsync(cancellationToken) : Task.CompletedTask;
    }
}

[Configuration("WorkerStartup", Kind = ConfigurationKind.Startup, DefinitionKey = KEY, RequiredByRoles = ["ordering.worker"])]
public sealed class WorkerStartupOptions
{
    internal const string KEY = "test.worker-startup";

    [Range(1, 10)]
    public int Attempts { get; set; } = 3;
}

[Configuration("SharedStartup", Kind = ConfigurationKind.Startup, DefinitionKey = "test.shared-startup")]
public sealed class SharedStartupOptions : IValidatableObject
{
    [Range(1, 10)]
    public int Count { get; set; } = 1;

    internal int ValidationCalls { get; private set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ValidationCalls++;
        return [];
    }
}

[Configuration("NestedStartup", Kind = ConfigurationKind.Startup, DefinitionKey = "test.nested-startup", RequiredByRoles = ["ordering.worker"])]
public sealed class NestedStartupOptions
{
    public Dictionary<string, NestedRule> Values { get; set; } = [];

    public sealed class NestedRule : IValidatableObject
    {
        public string Value { get; set; } = "";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
            [new ValidationResult($"Unexpected input {Value}", [nameof(Value)])];
    }
}
