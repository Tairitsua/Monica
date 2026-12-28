using Monica.UI.Hosting;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;

namespace Monica.Configuration.UI.State;

/// <summary>Owns independently accepted storage and operation-state reads for one page.</summary>
/// <remarks>
/// These reads are separate observations, not a transaction or health probe. Failures invalidate only their own
/// evidence; pending refreshes retain it. Services are borrowed. Await disposal to drain tokenless producers.
/// </remarks>
internal sealed class ConfigurationStoragePageState : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime;
    private readonly Func<Task<Result<ConfigurationStorageOverview>>> _overview;
    private readonly Func<Task<Result<IReadOnlyList<ConfigurationStoreState>>>> _storeStates;

    internal ConfigurationStoragePageState(ConfigurationDiagnosticsFacade facade, string unavailableText,
        OperationLifetime lifetime)
        : this(() => facade.GetStorageOverviewAsync(), () => facade.GetStoreStatesAsync(), unavailableText, lifetime: lifetime) { }

    internal ConfigurationStoragePageState(Func<Task<Result<ConfigurationStorageOverview>>> overview,
        Func<Task<Result<IReadOnlyList<ConfigurationStoreState>>>> storeStates,
        string unavailableText,
        TimeProvider? timeProvider = null, OperationLifetime? lifetime = null)
    {
        _lifetime = lifetime ?? new();
        _overview = overview;
        _storeStates = storeStates;
        Overview = new(_lifetime, unavailableText, timeProvider, staleCopy: value => value);
        StoreStates = new(_lifetime, unavailableText, timeProvider, staleCopy: value => value);
    }

    internal ConfigurationReadState<ConfigurationStorageOverview> Overview { get; }
    internal ConfigurationReadState<IReadOnlyList<ConfigurationStoreState>> StoreStates { get; }
    internal bool Loading => Overview.Loading || StoreStates.Loading;
    internal bool HasAcceptedEvidence => Overview.HasLoaded || StoreStates.HasLoaded;

    /// <summary>Attempts each read independently; an unavailable read does not prevent the others completing.</summary>
    internal Task LoadAsync() => _lifetime.RunAsync(async _ =>
    {
        long overview = 0, states = 0;
        // Reserve both generations atomically before any facade's synchronous prefix can re-enter refresh.
        if (!_lifetime.TryApply(() =>
            {
                overview = Overview.BeginRead();
                states = StoreStates.BeginRead();
            })) return;
        await Task.WhenAll(
            Overview.ReadReservedAsync(overview, _overview),
            StoreStates.ReadReservedAsync(states, _storeStates, values => Array.AsReadOnly(values.ToArray())));
    });

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
