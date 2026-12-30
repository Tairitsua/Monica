using Monica.Core.Skills.Annotations;
using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Core;
using Monica.Core.Configuration;
using Monica.Core.Results;

namespace Monica.Configuration.Facades;

/// <summary>Reads and edits local configuration definitions in the caller scope.</summary>
[SkillSource("configuration")]
public sealed class ConfigurationFacade
{
    private readonly IConfigurationDefinitionRegistry definitionRegistry;
    private readonly ConfigurationRuntimeContext runtimeContext;
    private readonly ConfigurationEffectiveStateReader states;
    private readonly ConfigurationMutationGroupApplyService? mutations;
    private readonly IPermissionAuthorizer authorizer;
    private readonly ConfigurationOperationAccess operationAccess;
    private readonly ILogger<ConfigurationFacade>? logger;

    internal ConfigurationFacade(IConfigurationDefinitionRegistry definitionRegistry,
        ConfigurationRuntimeContext runtimeContext,
        ConfigurationEffectiveStateReader states,
        ConfigurationMutationGroupApplyService? mutations,
        IPermissionAuthorizer authorizer,
        ConfigurationOperationAccess operationAccess,
        ILogger<ConfigurationFacade>? logger)
    {
        this.definitionRegistry = definitionRegistry;
        this.runtimeContext = runtimeContext;
        this.states = states;
        this.mutations = mutations;
        this.authorizer = authorizer;
        this.operationAccess = operationAccess;
        this.logger = logger;
    }

    /// <summary>Static host composition fact. Store data is available only through authorized operations.</summary>
    public bool HasManagedStore => mutations is not null;
    /// <summary>Frozen host activation constraint, independent of the caller’s permissions.</summary>
    public string? MaintenanceReadOnlyReason => runtimeContext.MaintenanceReadOnlyReason;

    private ConfigurationMutationGroupApplyService Mutations => mutations
        ?? throw new InvalidOperationException("Editing requires a Managed store.");

    /// <summary>Lists the local definitions without querying persistence.</summary>
    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationDefinitionSummary>>> GetDefinitionsAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(() => Task.FromResult<IReadOnlyList<ConfigurationDefinitionSummary>>(
            definitionRegistry.GetAll().Select(ToSummary).ToArray()), ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<ConfigurationDefinitionDetail>> GetDefinitionAsync(string definitionKey, CancellationToken cancellationToken = default) =>
        ReadAsync(() => Task.FromResult(new ConfigurationDefinitionDetail { Definition = definitionRegistry.GetRequired(definitionKey) }),
            ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<ConfigurationDefinitionState>> GetDefinitionStateAsync(string definitionKey, CancellationToken cancellationToken = default) => ReadAsync(async () =>
        await states.ReadDefinitionAsync(definitionRegistry.GetRequired(definitionKey), cancellationToken),
            redact: ConfigurationReadProjection.State, ct: cancellationToken);

    [SkillTool(Permission = ConfigurationPermissions.View)]
    public Task<Result<IReadOnlyList<ConfigurationDefinitionState>>> GetDefinitionStatesAsync(CancellationToken cancellationToken = default) => ReadAsync(async () =>
        await states.ReadDefinitionsAsync(definitionRegistry.GetAll(), cancellationToken),
            redact: rows => rows.Select(ConfigurationReadProjection.State).ToArray(), ct: cancellationToken);

    /// <summary>Reads only the selected active definition states in one batch.</summary>
    public Task<Result<IReadOnlyList<ConfigurationDefinitionState>>> GetDefinitionStatesAsync(
        IReadOnlyCollection<string> definitionKeys, CancellationToken cancellationToken = default) => ReadAsync(async () =>
        await states.ReadDefinitionsAsync(
            definitionKeys.Distinct(StringComparer.OrdinalIgnoreCase).Select(definitionRegistry.GetRequired).ToArray(), cancellationToken),
            redact: rows => rows.Select(ConfigurationReadProjection.State).ToArray(), ct: cancellationToken);

    public Task<Result<ConfigurationEffectiveValue>> GetEffectiveValueAsync(string definitionKey, LogicalPath logicalPath, CancellationToken cancellationToken = default) => ReadAsync(async () =>
        await states.ReadValueAsync(definitionRegistry.GetRequired(definitionKey), logicalPath, cancellationToken),
            redact: value => ConfigurationReadProjection.Value(value, definitionRegistry), ct: cancellationToken);

    /// <summary>Previews the current effective candidate once without persisting the target patches.</summary>
    public Task<Result<ConfigurationMutationGroupValidationPreview>> PreviewMutationGroupAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken cancellationToken = default) =>
        ReadAsync(() => Mutations.PreviewAsync(request, cancellationToken),
            ConfigurationPermissions.Edit, redact: preview => preview with { Issues = ConfigurationReadProjection.Issues(preview.Issues) }, ct: cancellationToken);

    /// <summary>Commits definition edits atomically and reports validation, concurrency and post-commit outcomes.</summary>
    public Task<Result<ConfigurationMutationGroupApplyResult>> ApplyMutationGroupAsync(
        ConfigurationMutationGroupApplyRequest request, CancellationToken cancellationToken = default) =>
        ApplyAsync(context => Mutations.ApplyAsync(request with { Context = context }, cancellationToken), cancellationToken);

    public Task<Result<ConfigurationMutationGroupApplyResult>> MutateAsync(ConfigurationMutationRequest request,
        CancellationToken cancellationToken = default) => ApplyMutationGroupAsync(new()
    {
        Label = $"Edit {request.DefinitionKey}", Reason = request.Reason, Commands = [new ConfigurationMutationCommand
        {
            RequestId = Guid.CreateVersion7().ToString("D"), DefinitionKey = request.DefinitionKey, LogicalPath = request.LogicalPath,
            MutationKind = request.MutationKind, Value = request.Value, ExpectedVersion = request.ExpectedVersion
        }]
    }, cancellationToken);

    internal async Task<Result<T>> ExecuteEditAsync<T>(Func<ConfigurationAccess, Task<T>> operation, CancellationToken ct)
    {
        var access = await operationAccess.WriteAsync(ct);
        if (!access.Decision.IsAllowed) return access.Decision.ToFailure<T>();
        try { return Result.Success(await operation(access)); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure<T>(FailureMessage(exception), ErrorStatus(exception)); }
    }

    internal async Task<Result<ConfigurationMutationGroupApplyResult>> ApplyAsync(
        Func<ConfigurationMutationContext, Task<ConfigurationMutationGroupApplyResult>> operation, CancellationToken cancellationToken)
    {
        var result = await ExecuteEditAsync(async access =>
            ConfigurationReadProjection.Applied(await operation(access.Context), access.Sensitive), cancellationToken);
        if (result.Data is { } applied)
        {
            result.Status = Status(applied);
            result.Message = applied.Message;
        }
        return result;
    }

    internal static ResultStatus Status(ConfigurationMutationGroupApplyResult result) => result.Status switch
    {
        ConfigurationMutationGroupApplyStatus.Applied => ResultStatus.Ok,
        ConfigurationMutationGroupApplyStatus.Conflict => ResultStatus.Conflict,
        ConfigurationMutationGroupApplyStatus.Rejected when result.Issues.Count > 0 => ResultStatus.BadRequest,
        _ => ResultStatus.InternalError
    };

    internal async Task<Result<T>> ReadAsync<T>(Func<Task<T>> operation,
        string permission = ConfigurationPermissions.View, Func<T, T>? redact = null, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(permission, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<T>();

        try
        {
            var data = await operation();
            if (redact is not null && !(await authorizer.AuthorizeAsync(ConfigurationPermissions.ViewSensitive, ct: ct)).IsAllowed)
                data = redact(data);
            return Result.Success(data);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure<T>(FailureMessage(exception), ErrorStatus(exception)); }
    }

    internal async Task<Result> WriteAsync(Func<Task> operation, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(ConfigurationPermissions.Purge, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        try { await operation(); return Result.Success(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return Result.Failure(FailureMessage(exception), ErrorStatus(exception)); }
    }

    internal string FailureMessage(Exception exception)
    {
        logger?.LogError(exception, "Configuration operation failed.");
        return ErrorStatus(exception) switch
        {
            ResultStatus.Conflict => "Configuration changed. Refresh before retrying.",
            ResultStatus.NotFound => "The requested configuration entry was not found.",
            ResultStatus.BadRequest => "The configuration request was rejected.",
            _ => "Configuration operation failed."
        };
    }

    internal static ResultStatus ErrorStatus(Exception exception) => exception switch
    {
        ConfigurationConcurrencyConflictException => ResultStatus.Conflict,
        KeyNotFoundException => ResultStatus.NotFound,
        ConfigurationValidationFailedException or ArgumentException or InvalidOperationException => ResultStatus.BadRequest,
        _ => ResultStatus.InternalError
    };
    private static ConfigurationDefinitionSummary ToSummary(ConfigurationDefinition definition)
    {
        return new ConfigurationDefinitionSummary
        {
            Kind = definition.Kind,
            DefinitionKey = definition.DefinitionKey,
            SectionPath = definition.SectionPath,
            DisplayName = definition.DisplayName,
            Description = definition.Description,
            ClrTypeName = definition.ClrTypeName,
            FromProject = definition.FromProject,
            Category = definition.Category,
        };
    }
}
