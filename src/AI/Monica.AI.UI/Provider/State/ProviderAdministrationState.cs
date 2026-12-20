using Monica.UI.Hosting;
using System.Diagnostics;
using Microsoft.Extensions.Localization;
using Monica.AI.Configuration.Facades;
using Monica.AI.Configuration.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.Provider.Components;
using Monica.Core.Results;
using Monica.Core.Configuration;

namespace Monica.AI.UI.Provider.State;

/// <summary>Owns the last adopted settings snapshot and serializes this route's operations.</summary>
internal sealed class ProviderAdministrationState(
    AIConfigurationFacade configuration,
    IStringLocalizer<AIResource> localizer,
    AIWorkspaceProbeJournal probes) : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime = new();
    internal AIConfigurationSnapshot Snapshot { get; private set; } = new();
    internal DateTimeOffset? CapturedAt { get; private set; }
    internal bool HasLoaded => CapturedAt.HasValue;
    internal bool CanEdit => Snapshot.EditRevision is not null && !IsStale;
    internal bool IsBusy { get; private set; }
    internal bool IsStale { get; private set; }
    internal bool IsRetired => _lifetime.IsRetired;
    internal string? Error { get; private set; }

    internal ProviderEditCapture Capture(AIProviderSettings? provider) => new(this, Snapshot.Revision, Snapshot.EditRevision, provider);
    internal ProviderProbeOutcome? Probe(string provider, string? model = null) =>
        probes.Providers.GetValueOrDefault((Snapshot.Revision, provider, model ?? ""));
    private string GenericError => localizer["Error:Generic"];

    internal Task<string?> RefreshAsync() => RunAsync(async token =>
    {
        var diagnostic = Adopt(await configuration.GetAsync(token), token);
        _lifetime.TryApply(() => IsStale = diagnostic is not null && HasLoaded);
        return diagnostic;
    });

    internal Task<string?> SaveProviderAsync(ProviderEditCapture capture, ProviderConfigurationEdit edit, CancellationToken ct = default)
    {
        if (!Owns(capture) || capture.EditRevision is null || capture.Provider is { } original && !Same(original.Configuration.ProviderId, edit.Configuration.ProviderId)
            || capture.Provider is null && Snapshot.Providers.Any(item => Same(item.Configuration.ProviderId, edit.Configuration.ProviderId)))
            return Task.FromResult<string?>(GenericError);
        return RunAsync(async token => Adopt(await configuration.UpsertProviderAsync(edit.Configuration,
            edit.ApiKey, edit.ClearApiKey, capture.EditRevision, token), token), ct);
    }

    internal Task<string?> SaveModelAsync(ProviderEditCapture capture, AIModelConfiguration? original, AIModelConfiguration saved, CancellationToken ct)
    {
        if (capture.Provider is not { } provider) return Task.FromResult<string?>(GenericError);
        var models = provider.Configuration.Models;
        if (models.Any(model => !Same(model.ModelName, original?.ModelName) && Same(model.ModelName, saved.ModelName)))
            return Task.FromResult<string?>(localizer["Settings:DuplicateModelId"].Value);
        var updated = original is null ? models.Append(saved).ToArray()
            : models.Select(model => Same(model.ModelName, original.ModelName) ? saved : model).ToArray();
        var modelDefault = original is not null && Same(provider.Configuration.DefaultModel, original.ModelName)
            ? saved.Kind == AIModelKind.Chat ? saved.ModelName : null
            : provider.Configuration.DefaultModel;
        return SaveProviderAsync(capture, new(provider.Configuration with { Models = updated, DefaultModel = modelDefault }, null, false), ct);
    }

    internal Task<string?> SaveModelListAsync(ProviderEditCapture capture, IReadOnlyList<AIModelConfiguration> models, CancellationToken ct)
    {
        if (capture.Provider is not { } provider) return Task.FromResult<string?>(GenericError);
        var modelDefault = provider.Configuration.DefaultModel;
        return SaveProviderAsync(capture, new(provider.Configuration with
        {
            Models = models,
            DefaultModel = models.Any(model => model.Kind == AIModelKind.Chat && Same(model.ModelName, modelDefault)) ? modelDefault : null
        }, null, false), ct);
    }

    internal Task<string?> ResetOrRemoveAsync(ProviderEditCapture capture, bool reset)
    {
        if (!Owns(capture) || capture.EditRevision is null || capture.Provider is not { } provider || reset != provider.IsCodeDefined)
            return Task.FromResult<string?>(GenericError);
        return RunAsync(async token => Adopt(reset
            ? await configuration.ResetProviderAsync(provider.Configuration.ProviderId, capture.EditRevision, token)
            : await configuration.RemoveProviderAsync(provider.Configuration.ProviderId, capture.EditRevision, token), token));
    }

    internal Task<string?> TestAsync(ProviderEditCapture capture, AIModelConfiguration? model = null)
    {
        if (!Owns(capture) || capture.Provider is not { } provider || model is not null &&
            (model.Kind != AIModelKind.Chat || !provider.Configuration.Models.Contains(model)))
            return Task.FromResult<string?>(GenericError);
        return RunAsync(async token =>
        {
            var id = provider.Configuration.ProviderId;
            var observation = await ProviderProbeOutcome.ObserveAsync(configuration, id, model?.ModelName, GenericError, token);
            _lifetime.TryApply(() => probes.Providers[(capture.Revision, id, model?.ModelName ?? "")] = observation);
            return null;
        });
    }

    private bool Owns(ProviderEditCapture capture) => ReferenceEquals(capture.Owner, this) && !IsRetired;

    private string? Adopt(Result<AIConfigurationSnapshot> result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (result.IsFailure() || result.Data is not { } snapshot) return result.Message ?? GenericError;
        _lifetime.TryApply(() =>
        {
            Snapshot = snapshot;
            CapturedAt = DateTimeOffset.UtcNow;
            IsStale = false;
        });
        return null;
    }

    private async Task<string?> RunAsync(Func<CancellationToken, Task<string?>> work, CancellationToken ct = default)
    {
        var admitted = false;
        _lifetime.TryApply(() =>
        {
            if (IsBusy) return;
            IsBusy = true;
            Error = null;
            admitted = true;
        });
        if (!admitted) return GenericError;
        try
        {
            return await _lifetime.RunAsync(async token =>
            {
                var diagnostic = await work(token);
                token.ThrowIfCancellationRequested();
                _lifetime.TryApply(() => Error = diagnostic);
                return diagnostic;
            }, ct);
        }
        catch (OperationCanceledException) when (_lifetime.Token.IsCancellationRequested || ct.IsCancellationRequested) { return GenericError; }
        catch (Exception) { _lifetime.TryApply(() => Error = GenericError); return GenericError; }
        finally { _lifetime.TryApply(() => IsBusy = false); }
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}

internal sealed record ProviderEditCapture(object Owner, long Revision, OptionsRevision? EditRevision, AIProviderSettings? Provider);
internal sealed record ProviderProbeOutcome(DateTimeOffset TestedAt, TimeSpan Duration, bool Success, string? Error)
{
    internal static async Task<ProviderProbeOutcome> ObserveAsync(AIConfigurationFacade configuration, string provider,
        string? model, string fallbackError, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var result = model is null
            ? await configuration.TestProviderAsync(provider, ct)
            : await configuration.TestModelAsync(provider, model, ct);
        ct.ThrowIfCancellationRequested();
        var error = result.IsFailure() ? result.Message ?? fallbackError : null;
        return new(DateTimeOffset.UtcNow, Stopwatch.GetElapsedTime(start), error is null, error);
    }
}
