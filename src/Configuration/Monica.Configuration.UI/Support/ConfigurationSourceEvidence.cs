using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Support;

/// <summary>Indexes one accepted inventory independently of the current provider, search and filters.</summary>
internal sealed class ConfigurationSourceEvidence
{
    internal sealed record Provider(ConfigurationSourceInventory Inventory, int ManagedEffective, int Overrides)
    {
        internal ConfigurationSourceDescriptor Source => Inventory.Source;
        internal int Shadowed => Inventory.SuppliedValueCount - Inventory.EffectiveValueCount;
    }

    internal sealed record Contribution(ConfigurationSourceDescriptor Source, ConfigurationSourceInventoryItem Item);

    internal enum Effect { StoreShadowed, StartupCandidate, Barrier, Cleared, StoreEffective, ProviderOverride, Unknown }

    internal sealed record KeyEvidence(IReadOnlyList<Contribution> Layers)
    {
        internal ConfigurationSourceInventoryItem Item => Layers[0].Item;
        internal Contribution? Winner { get; } = Layers.FirstOrDefault(layer => layer.Item.IsEffective);
        internal Contribution? Store { get; } = Layers.FirstOrDefault(layer => layer.Source.Kind == ConfigurationSourceKind.MonicaEffectiveStore);
        internal ConfigurationSourceInventoryItem? Blocked { get; } = Layers.FirstOrDefault(layer => layer.Item.BarrierPath is not null)?.Item;
        internal bool Contested => Layers.Count > 1 || Blocked is not null;
        internal ConfigurationEffectiveValue? Actual { get; init; }

        // A null provider string also represents an empty object. Only typed evidence can identify JSON null.
        internal Effect Outcome => Winner switch
        {
            null => Blocked is not null ? Effect.Barrier : Effect.Unknown,
            _ when Store is { Item.IsEffective: false } => Effect.StoreShadowed,
            _ when Actual?.StartupCandidate?.RequiresRestart == true => Effect.StartupCandidate,
            { Source.Kind: ConfigurationSourceKind.MonicaEffectiveStore } winner =>
                winner.Item.DisplayValue is null && Actual?.SnapshotValue?.Json == "null"
                && Actual.EffectiveSource?.SourceKey == winner.Source.SourceKey ? Effect.Cleared : Effect.StoreEffective,
            _ => Effect.ProviderOverride
        };
    }

    private readonly Dictionary<string, KeyEvidence> _keys;
    internal IReadOnlyList<Provider> Providers { get; }
    internal IReadOnlyList<KeyEvidence> Contested { get; private set; } = [];
    internal int Contributions { get; }
    internal int DistinctKeys => _keys.Count;
    internal int MaxSupplied { get; }
    internal int StoreShadowed { get; private set; }
    internal bool DetailsUnavailable { get; private set; }

    private ConfigurationSourceEvidence(IReadOnlyList<ConfigurationSourceInventory> inventories)
    {
        var overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, List<Contribution>>(StringComparer.OrdinalIgnoreCase);
        foreach (var inventory in inventories)
        {
            foreach (var item in inventory.Items)
            {
                if (!byPath.TryGetValue(item.ConfigurationPath, out var layers))
                    byPath.Add(item.ConfigurationPath, layers = []);
                layers.Add(new(inventory.Source, item));
                if (item.OverridingSource is { } higher)
                    overrides[higher.SourceKey] = overrides.GetValueOrDefault(higher.SourceKey) + 1;
            }
        }

        _keys = byPath.ToDictionary(pair => pair.Key, pair => new KeyEvidence(pair.Value), StringComparer.OrdinalIgnoreCase);
        Contributions = inventories.Sum(inventory => inventory.SuppliedValueCount);
        MaxSupplied = Math.Max(1, inventories.Select(inventory => inventory.SuppliedValueCount).DefaultIfEmpty().Max());
        Providers = inventories.Select(inventory => new Provider(inventory,
            inventory.Items.Count(item => item.IsEffective && item.IsManagedByMonica),
            overrides.GetValueOrDefault(inventory.Source.SourceKey))).ToArray();
    }

    internal KeyEvidence? Find(string? path) => path is null ? null : _keys.GetValueOrDefault(path);

    internal static async Task<ConfigurationSourceEvidence> CreateAsync(IReadOnlyList<ConfigurationSourceInventory> inventories,
        ConfigurationFacade facade, CancellationToken cancellationToken)
    {
        var evidence = new ConfigurationSourceEvidence(inventories);
        var contested = evidence._keys.Values.Where(key => key.Contested).ToArray();
        if (contested.Any(key => key.Winner?.Item.DefinitionKey is not null))
            await evidence.AddDefinitionEvidenceAsync(contested, facade, cancellationToken);

        evidence.Contested = contested.OrderBy(key => key.Outcome)
            .ThenBy(key => key.Item.ConfigurationPath, StringComparer.OrdinalIgnoreCase).ToArray();
        evidence.StoreShadowed = contested.Count(key => key.Outcome == Effect.StoreShadowed);
        return evidence;
    }

    // Only Startup candidates and ambiguous Store values need a second read. Precedence stays with the inspector.
    private async Task AddDefinitionEvidenceAsync(KeyEvidence[] contested, ConfigurationFacade facade, CancellationToken token)
    {
        var catalog = await facade.GetDefinitionsAsync(token);
        if (catalog.IsFailure() || catalog.Data is null)
        {
            DetailsUnavailable = true;
            return;
        }

        var startupKeys = catalog.Data.Where(definition => definition.Kind == ConfigurationKind.Startup)
            .Select(definition => definition.DefinitionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = contested.Select(key => key.Winner)
            .Where(winner => winner?.Item.DefinitionKey is { } definition &&
                (startupKeys.Contains(definition) || winner is { Source.Kind: ConfigurationSourceKind.MonicaEffectiveStore, Item.DisplayValue: null, Item.IsSensitive: false }))
            .Select(winner => winner!.Item.DefinitionKey!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (targets.Length == 0) return;

        var states = await facade.GetDefinitionStatesAsync(targets, token);
        if (states.IsFailure() || states.Data is null)
        {
            DetailsUnavailable = true;
            return;
        }

        var values = new Dictionary<string, ConfigurationEffectiveValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var state in states.Data)
        foreach (var value in state.EffectiveValues)
            if (value.ConfigurationPath is { } path) values.TryAdd(path, value);

        for (var i = 0; i < contested.Length; ++i)
        {
            var key = contested[i];
            if (values.TryGetValue(key.Item.ConfigurationPath, out var actual)
                && string.Equals(actual.DefinitionKey, key.Item.DefinitionKey, StringComparison.OrdinalIgnoreCase))
                contested[i] = _keys[key.Item.ConfigurationPath] = key with { Actual = actual };
        }
    }
}
