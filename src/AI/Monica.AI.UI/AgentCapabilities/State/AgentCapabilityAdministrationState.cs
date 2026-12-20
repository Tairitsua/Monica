using Monica.Core.Configuration;
using Monica.UI.Hosting;
using Microsoft.Extensions.Localization;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.Core.Results;

namespace Monica.AI.UI.AgentCapabilities.State;

/// <summary>Component-owned capability evidence and serialized commands; borrowed facades remain host-owned.</summary>
internal sealed class AgentCapabilityAdministrationState(
    AgentCapabilityFacade capabilities,
    McpFacade mcp,
    IStringLocalizer<AIResource> localizer,
    AIWorkspaceProbeJournal probes,
    AgentCapabilityKind catalogKind) : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    internal AgentCapabilityManagementInfo? Management { get; private set; }
    internal DateTimeOffset? CapturedAt { get; private set; }
    internal bool IsBusy { get; private set; }
    internal bool IsStale { get; private set; }
    internal bool IsRetired => _lifetime.IsRetired;
    internal string? Error { get; private set; }
    internal CapabilityProbeOutcome? Probe(string entry) =>
        Management is { } management ? probes.Mcp.GetValueOrDefault((management.Revision, entry)) : null;

    private Task<Result<AgentCapabilityManagementInfo>> ReadCatalogAsync(CancellationToken ct) =>
        catalogKind == AgentCapabilityKind.Mcp ? mcp.GetManagementInfoAsync(ct) : capabilities.GetManagementInfoAsync(ct);

    /// <summary>Reads current enablement and reuses cached discovery.</summary>
    internal Task<bool> LoadAsync(CancellationToken ct = default) =>
        RunOperationAsync(token => ReadManagementAsync(ReadCatalogAsync, token), false, ct);

    /// <summary>Explicitly retires cached discovery and circuit probe evidence before reading.</summary>
    internal Task<bool> ReloadAsync(CancellationToken ct = default) => RunOperationAsync(token =>
    {
        probes.Mcp.Clear();
        return ReadManagementAsync(catalogKind == AgentCapabilityKind.Mcp ? mcp.RefreshAsync : capabilities.RefreshAsync, token);
    }, false, ct);

    internal Task<CapabilityMutationOutcome> SetCatalogEnabledAsync(AgentCapabilityKind kind, bool enabled) =>
        MutateAsync(token => capabilities.SetCatalogEnabledAsync(kind, enabled, Management?.CapabilityRevision, token), probes.Mcp.Clear);

    internal Task<CapabilityMutationOutcome> SetEntryEnabledAsync(AgentCapabilityEntryInfo entry, bool enabled) => OwnsEntry(entry)
        ? MutateAsync(token => capabilities.SetEntryEnabledAsync(entry.Kind, entry.Name, enabled, Management?.CapabilityRevision, token),
            () => EvictMcpProbe(entry.Kind == AgentCapabilityKind.Mcp ? entry.Name : entry.SkillMcpServerName))
        : Task.FromResult(WriteFailed);

    internal Task<CapabilityMutationOutcome> SetSkillMcpServerEnabledAsync(AgentCapabilityEntryInfo entry, bool enabled) =>
        OwnsEntry(entry) && entry.Kind == AgentCapabilityKind.Skill && entry.CanExposeAsMcpServer
            ? MutateAsync(token => capabilities.SetSkillMcpServerEnabledAsync(entry.Name, enabled, Management?.CapabilityRevision, token),
                () => EvictMcpProbe(entry.SkillMcpServerName))
            : Task.FromResult(WriteFailed);

    /// <summary>Captures a profile's exact values so an old editor cannot replace refreshed profile settings.</summary>
    internal ExternalMcpProfileEditCapture CaptureExternalProfile(AgentCapabilityEntryInfo? entry) => new(
        this, Management?.ProfileRevision, entry?.Name, entry?.McpExternalProfile is { } profile
            ? profile with { Headers = new(profile.Headers, StringComparer.OrdinalIgnoreCase) } : null);

    /// <summary>Saves a submitted profile; dialog callers should use the captured-origin overload when editing.</summary>
    internal Task<CapabilityMutationOutcome> SaveExternalProfileAsync(ExternalMcpClientProfile profile, CancellationToken ct = default) =>
        MutateAsync(async token => (await mcp.SaveExternalProfileAsync(profile, Management?.ProfileRevision, token)).WithoutData(),
            () => EvictMcpProbe(profile.Name), ct, profile.Headers);

    internal Task<CapabilityMutationOutcome> SaveExternalProfileAsync(
        ExternalMcpProfileEditCapture capture, ExternalMcpClientProfile profile, CancellationToken ct = default)
    {
        if (!ReferenceEquals(capture.Owner, this) || IsRetired || capture.Revision != Management?.ProfileRevision) return Task.FromResult(WriteFailed);
        var existing = Management?.McpEntries.FirstOrDefault(entry => SameKey(entry.Name, profile.Name));
        if (capture.Profile is null)
        {
            if (existing is not null) return Task.FromResult(WriteFailed);
        }
        else if (!SameKey(capture.Name, profile.Name) || existing is not { IsUserManaged: true, McpExternalProfile: { } current }
                 || !SameProfile(capture.Profile, current))
        {
            return Task.FromResult(WriteFailed);
        }
        return SaveExternalProfileAsync(profile, ct);
    }

    internal Task<CapabilityMutationOutcome> DeleteExternalProfileAsync(AgentCapabilityEntryInfo entry) =>
        OwnsEntry(entry) && entry.IsUserManaged
            ? MutateAsync(token => mcp.DeleteExternalProfileAsync(entry.Name, Management?.ProfileRevision, token),
                () => EvictMcpProbe(entry.Name), headers: entry.McpExternalProfile?.Headers, warningKey: "DeletedNeedsReview")
            : Task.FromResult(WriteFailed);

    internal Task<string?> TestMcpAsync(AgentCapabilityEntryInfo entry)
    {
        if (!OwnsEntry(entry) || entry.Kind != AgentCapabilityKind.Mcp) return Task.FromResult<string?>(GenericError);
        var revision = Management!.Revision;
        return RunOperationAsync<string?>(async token =>
        {
            var result = await mcp.TestConnectivityAsync(entry.Name, token);
            token.ThrowIfCancellationRequested();
            var sanitized = result.Data is { } evidence
                ? evidence with { Message = Redact(evidence.Message, entry.McpExternalProfile?.Headers) } : null;
            var error = result.IsFailure() || sanitized is null
                ? Redact(result.Message ?? GenericError, entry.McpExternalProfile?.Headers)
                : sanitized.Success ? null : sanitized.Message;
            _lifetime.TryApply(() => probes.Mcp[(revision, entry.Key)] = new(entry.Key, entry.Name, revision, sanitized, error));
            return null;
        }, GenericError);
    }

    private Task<CapabilityMutationOutcome> MutateAsync(
        Func<CancellationToken, Task<Result>> command,
        Action evictProbes,
        CancellationToken ct = default, IReadOnlyDictionary<string, string>? headers = null,
        string warningKey = "SavedNeedsReview") =>
        RunOperationAsync(async token =>
        {
            var result = await command(token);
            if (result.IsFailure())
            {
                var error = Redact(result.Message ?? GenericError, headers);
                _lifetime.TryApply(() => Error = error);
                return new CapabilityMutationOutcome(CapabilityMutationStatus.WriteFailed, Error: error);
            }

            // The command committed. Cancellation or a failed readback must not turn it into a write failure.
            evictProbes();
            var saveWarning = string.IsNullOrWhiteSpace(result.Message)
                ? null : localizer[$"Capabilities:Administration:{warningKey}"].Value;
            var refreshed = await ReadManagementAsync(ReadCatalogAsync, token,
                persisted: true, headers: headers, saveWarning: saveWarning);
            if (!refreshed)
                return new CapabilityMutationOutcome(CapabilityMutationStatus.PersistedButRefreshFailed,
                    Warning: localizer["Capabilities:Administration:SavedRefreshFailed"].Value);

            return saveWarning is null
                ? new CapabilityMutationOutcome(CapabilityMutationStatus.Saved)
                : new CapabilityMutationOutcome(CapabilityMutationStatus.PersistedWithWarning, Warning: saveWarning);
        }, WriteFailed, ct);

    private async Task<bool> ReadManagementAsync(
        Func<CancellationToken, Task<Result<AgentCapabilityManagementInfo>>> producer,
        CancellationToken token, bool persisted = false, IReadOnlyDictionary<string, string>? headers = null,
        string? saveWarning = null)
    {
        try
        {
            var result = await producer(token);
            token.ThrowIfCancellationRequested();
            if (result.IsFailure() || result.Data is not { } management)
                return RetainSnapshot(result.Message ?? GenericError);

            return _lifetime.TryApply(() =>
            {
                Management = management;
                CapturedAt = DateTimeOffset.UtcNow;
                IsStale = false;
                Error = null;
            });
        }
        catch (Exception)
        {
            return RetainSnapshot(GenericError);
        }

        bool RetainSnapshot(string diagnostic)
        {
            var values = (Management?.McpEntries ?? []).SelectMany(entry => entry.McpExternalProfile?.Headers.Values.AsEnumerable() ?? [])
                .Concat(headers?.Values ?? []);
            var error = RedactValues(diagnostic, values);
            _lifetime.TryApply(() =>
            {
                IsStale = persisted || Management is not null;
                Error = saveWarning is null ? error : $"{saveWarning} {error}";
            });
            return false;
        }
    }

    private async Task<T> RunOperationAsync<T>(Func<CancellationToken, Task<T>> work, T failure, CancellationToken ct = default)
    {
        var admitted = false;
        _lifetime.TryApply(() =>
        {
            if (IsBusy) return;
            IsBusy = true;
            if (!IsStale) Error = null;
            admitted = true;
        });
        if (!admitted) return failure;
        try
        {
            return await _lifetime.RunAsync(async token =>
            {
                token.ThrowIfCancellationRequested();
                return await work(token);
            }, ct);
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested || ct.IsCancellationRequested) { return failure; }
        catch (Exception) { _lifetime.TryApply(() => Error = GenericError); return failure; }
        finally { _lifetime.TryApply(() => IsBusy = false); }
    }

    private bool OwnsEntry(AgentCapabilityEntryInfo entry) => !IsRetired
        && Management?.Entries.Any(item => ReferenceEquals(item, entry)) == true;
    private string GenericError => localizer["Error:Generic"].Value;
    private CapabilityMutationOutcome WriteFailed => new(CapabilityMutationStatus.WriteFailed, Error: GenericError);

    private void EvictMcpProbe(string? name)
    {
        if (name is null) return;
        var entryKey = AgentCapabilityKey.Create(AgentCapabilityKind.Mcp, name);
        foreach (var key in probes.Mcp.Keys.Where(key => SameKey(key.Entry, entryKey)))
            probes.Mcp.TryRemove(key, out _);
    }

    private static bool SameKey(string? left, string? right) => left is not null && right is not null
        && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    private static string Redact(string diagnostic, IReadOnlyDictionary<string, string>? headers) =>
        RedactValues(diagnostic, headers?.Values ?? []);

    private static string RedactValues(string diagnostic, IEnumerable<string> values)
    {
        foreach (var value in values.Where(static value => !string.IsNullOrEmpty(value))
                     .SelectMany(static value => new[] { value, value.Trim() })
                     .Where(static value => !string.IsNullOrEmpty(value)).Distinct().OrderByDescending(static value => value.Length))
            diagnostic = diagnostic.Replace(value, "[redacted]", StringComparison.Ordinal);
        return diagnostic;
    }

    private static bool SameProfile(ExternalMcpClientProfile left, ExternalMcpClientProfile right) =>
        SameKey(left.Name, right.Name) && left.Description == right.Description && left.Endpoint == right.Endpoint
        && left.TransportMode == right.TransportMode && left.ConnectionTimeoutSeconds == right.ConnectionTimeoutSeconds
        && left.IsAgentToolEnabled == right.IsAgentToolEnabled && left.Origin == right.Origin
        && left.Headers.Count == right.Headers.Count && left.Headers.All(header =>
            right.Headers.TryGetValue(header.Key, out var value) && value == header.Value);

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}

/// <summary>Distinguishes a failed command from a committed command with incomplete follow-up.</summary>
internal enum CapabilityMutationStatus
{
    WriteFailed,
    Saved,
    PersistedButRefreshFailed,
    PersistedWithWarning
}

internal sealed record CapabilityMutationOutcome(CapabilityMutationStatus Status, string? Error = null, string? Warning = null)
{
    internal bool Persisted => Status != CapabilityMutationStatus.WriteFailed;
}

/// <summary>Profile draft origin used for comparison after an editor awaits user input.</summary>
internal sealed record ExternalMcpProfileEditCapture(object Owner, OptionsRevision? Revision, string? Name, ExternalMcpClientProfile? Profile);

/// <summary>Actual probe evidence; a failed result envelope has no fabricated tool count or test timing.</summary>
internal sealed record CapabilityProbeOutcome(string EntryKey, string EntryName, long Revision, McpConnectivityTestResult? Result, string? Error);
