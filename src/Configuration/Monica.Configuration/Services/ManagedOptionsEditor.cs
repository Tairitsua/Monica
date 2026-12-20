using Microsoft.Extensions.Configuration;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;
using Monica.Core.Configuration;

namespace Monica.Configuration.Services;

/// <summary>Uses the same candidate binder, target patches and commit pipeline as the configuration workbench.</summary>
internal sealed class ManagedOptionsEditor<T>(
    ConfigurationOperationAccess access,
    ConfigurationLocalDefinitionRegistry definitions,
    ConfigurationTargetReader targets,
    ConfigurationObjectMaterializer materializer,
    ConfigurationMutationGroupApplyService mutations) : IOptionsEditor<T> where T : class
{
    private readonly ConfigurationLocalDefinitionDescriptor _local = definitions.GetRequired(typeof(T));

    public async Task<OptionsDocument<T>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var caller = await access.ReadAsync(cancellationToken);
        if (!caller.Decision.IsAllowed) throw new UnauthorizedAccessException("Configuration read access is required.");
        var observed = await targets.ReadAsync([_local.Definition], cancellationToken);
        var target = observed[_local.Definition.DefinitionKey];
        return new(Bind(target, caller.Sensitive), Revision(target), target.RawJson is null);
    }

    public Task<OptionsWriteResult> UpdateAsync(Action<IOptionsEdit<T>> edit, string reason,
        CancellationToken cancellationToken = default) => ApplyAsync(null, edit, reason, cancellationToken);

    public Task<OptionsWriteResult> UpdateAsync(OptionsRevision expectedRevision, Action<IOptionsEdit<T>> edit, string reason,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(expectedRevision ?? throw new ArgumentNullException(nameof(expectedRevision)), edit, reason, cancellationToken);

    private async Task<OptionsWriteResult> ApplyAsync(OptionsRevision? expected, Action<IOptionsEdit<T>> edit,
        string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var caller = await access.ReadForUpdateAsync(ct);
        if (!caller.Decision.IsAllowed) return new(OptionsWriteStatus.Forbidden);

        var definition = _local.Definition;
        var observed = await targets.ReadAsync([definition], ct);
        var target = observed[definition.DefinitionKey];
        var revision = Revision(target);
        if (expected is not null && revision != expected) return new(OptionsWriteStatus.Conflict);

        var commands = new List<ConfigurationMutationCommand>();
        var value = Bind(target, caller.Sensitive);
        edit(new ManagedOptionsEdit<T>(value, definition, _local.Root, LogicalPath.Root, revision, commands));
        if (commands.Count == 0) return new(OptionsWriteStatus.Unchanged);

        var result = await mutations.ApplyAsync(new()
        {
            Label = $"Edit {definition.DisplayName ?? definition.DefinitionKey}",
            Reason = reason,
            Context = caller.Context,
            Commands = commands
        }, ct, observedTargets: observed);
        result = ConfigurationReadProjection.Applied(result, caller.Sensitive);
        var status = result.Status switch
        {
            ConfigurationMutationGroupApplyStatus.Applied => OptionsWriteStatus.Applied,
            ConfigurationMutationGroupApplyStatus.Conflict => OptionsWriteStatus.Conflict,
            ConfigurationMutationGroupApplyStatus.Rejected when result.Issues.Count != 0 => OptionsWriteStatus.ValidationFailed,
            _ => OptionsWriteStatus.Failed
        };
        return new(status)
        {
            Message = result.Message,
            Issues = result.Issues.Select(issue => new OptionsWriteIssue(issue.LogicalPath.ToCanonicalString(), issue.Message)).ToArray(),
            RequiresRestart = result.Outcomes.Any(outcome => outcome.Result?.RequiresRestart == true),
            Warnings = result.PostCommitIssues.Select(issue => issue.Message).ToArray()
        };
    }

    private T Bind(ConfigurationTargetDocument target, bool sensitive)
    {
        // The local options monitor can lag the persisted target. Replace its contribution with this exact read.
        using var candidate = (ConfigurationRoot)ConfigurationTargetReader.CreateCandidate(target, target.RawJson, targets.CaptureRuntime());
        var value = (T)materializer.Materialize(target.Definition, candidate);
        if (!sensitive) ConfigurationReadProjection.RedactOptions(_local, value);
        return value;
    }

    private static OptionsRevision Revision(ConfigurationTargetDocument target) =>
        new(target.Definition.DefinitionKey, target.SourceKey, target.Source is null ? target.Version ?? 0 : null, target.Revision);
}
