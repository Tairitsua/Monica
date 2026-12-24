using Monica.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Binding;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Metrics;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;
using Monica.Modules;

namespace Monica.Configuration.Projection;

/// <summary>
/// Single Microsoft.Extensions.Configuration provider that exposes Monica effective value documents.
/// </summary>
internal sealed class MonicaConfigurationProvider(MonicaConfigurationProviderAccessor accessor)
    : ConfigurationProvider, IConfigurationValueShapeProvider
{
    private readonly Lock _projectionLock = new();
    private readonly ConfigurationChildKeyIndex _childKeys = new();
    private Dictionary<string, long?> _loadedVersionsByDefinitionKey = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, ConfigurationValueShape> _shapes = new Dictionary<string, ConfigurationValueShape>(StringComparer.OrdinalIgnoreCase);
    private long _reloadCount;
    private long _failedReloadCount;
    private DateTimeOffset? _lastReloadedAt;
    private DateTimeOffset? _lastFailedAt;
    private TimeSpan? _lastReloadDuration;
    private string? _lastFailureMessage;

    /// <inheritdoc />
    public override void Load()
    {
        ReloadAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Reloads effective value documents and emits a new flat configuration projection.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task ReloadAsync(CancellationToken cancellationToken) =>
        UpdateAsync(null, null, cancellationToken);

    internal Task ReloadDefinitionsAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
        UpdateAsync(keys, null, ct);

    internal Task InitializeAsync(IReadOnlyDictionary<string, ConfigurationTargetDocument> documents, CancellationToken ct) =>
        UpdateAsync(null, documents, ct);

    private readonly HashSet<string> _removed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ConfigurationReloadToken> _tokens = new(StringComparer.OrdinalIgnoreCase);

    internal Microsoft.Extensions.Primitives.IChangeToken Watch(string definitionKey)
    {
        lock (_projectionLock)
        {
            if (!_tokens.TryGetValue(definitionKey, out var token)) _tokens[definitionKey] = token = new();
            return token;
        }
    }

    private async Task UpdateAsync(IReadOnlyCollection<string>? keys,
        IReadOnlyDictionary<string, ConfigurationTargetDocument>? initial, CancellationToken ct)
    {
        if (accessor.ServiceProvider is not { } services) return;
        var started = TimeProvider.System.GetTimestamp();
        var registry = services.GetRequiredService<IConfigurationDefinitionRegistry>();
        var store = services.GetRequiredService<IConfigurationStore>();
        var tracker = services.GetRequiredService<IConfigurationStoreStateTracker>();
        var metrics = services.GetRequiredService<ConfigurationMetricsRecorder>();
        try
        {
            var definitions = keys is null
                ? registry.GetAll().Where(d => d.Kind == ConfigurationKind.Managed).ToArray()
                : keys.Distinct(StringComparer.OrdinalIgnoreCase).Select(registry.GetRequired)
                    .Where(d => d.Kind == ConfigurationKind.Managed).ToArray();
            var documents = initial ?? await services.GetRequiredService<ConfigurationTargetReader>().ReadAsync(definitions, ct);
            var updates = definitions.Select(d => documents[d.DefinitionKey])
                .Select(doc => (Document: doc, Projection: ConfigurationTargetReader.ProjectTarget(doc.Definition, doc.RawJson)))
                .ToArray();
            List<ConfigurationReloadToken> changed = [];
            lock (_projectionLock)
            {
                var values = keys is null ? new(StringComparer.OrdinalIgnoreCase) :
                    new Dictionary<string, string?>(Data, StringComparer.OrdinalIgnoreCase);
                var shapes = keys is null ? new(StringComparer.OrdinalIgnoreCase) :
                    new Dictionary<string, ConfigurationValueShape>(_shapes, StringComparer.OrdinalIgnoreCase);
                if (keys is null)
                {
                    _loadedVersionsByDefinitionKey.Clear();
                    _removed.Clear();
                }
                foreach (var (doc, projection) in updates)
                {
                    var key = doc.Definition.DefinitionKey;
                    if (keys is not null)
                    {
                        if (_loadedVersionsByDefinitionKey.GetValueOrDefault(key) is { } loaded &&
                            (doc.Version ?? 0) < loaded) continue;
                        RemoveSection(values, doc.Definition.SectionPath);
                        RemoveSection(shapes, doc.Definition.SectionPath);
                    }
                    foreach (var entry in projection.Values) values[entry.Key] = entry.Value;
                    foreach (var entry in projection.Shapes) shapes[entry.Key] = entry.Value;
                    _loadedVersionsByDefinitionKey[key] = doc.Version;
                    if (doc.RawJson is null) _removed.Add(key);
                    else _removed.Remove(key);
                    if (_tokens.Remove(key, out var token)) changed.Add(token);
                }
                Data = values;
                _shapes = shapes;
            }

            tracker.RecordSuccess(store.Descriptor.StoreKey);
            var elapsed = TimeProvider.System.GetElapsedTime(started);
            RecordReloadSuccess(elapsed);
            metrics.RecordReloadLatency(elapsed);
            List<Exception>? failures = null;
            foreach (var token in changed)
            {
                try { token.OnReload(); }
                catch (Exception ex) { (failures ??= []).Add(ex); }
            }
            OnReload();
            if (failures is not null) throw new AggregateException(failures);
        }
        catch (Exception ex)
        {
            RecordReloadFailure(ex);
            tracker.RecordFailure(store.Descriptor.StoreKey, ex);
            throw;
        }
    }

    private static void RemoveSection<T>(Dictionary<string, T> data, string section)
    {
        var prefix = section + ":";
        data.Remove(section);
        foreach (var key in data.Keys)
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) data.Remove(key);
    }

    /// <inheritdoc />
    public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        lock (_projectionLock) return _childKeys.GetChildKeys(Data, earlierKeys, parentPath);
    }

    public bool TryGetShape(string path, out ConfigurationValueShape shape)
    {
        lock (_projectionLock) return _shapes.TryGetValue(path, out shape);
    }

    /// <inheritdoc />
    public override void Set(string key, string? value)
    {
        lock (_projectionLock)
        {
            var next = ConfigurationValueProjectionFactory.Set(new Dictionary<string, string?>(Data, StringComparer.OrdinalIgnoreCase), _shapes, key, value);
            _shapes = next.Shapes;
            Data = new Dictionary<string, string?>(next.Values, StringComparer.OrdinalIgnoreCase);
        }
    }

    internal bool IsUnpersisted(string definitionKey)
    {
        lock (_projectionLock)
            return _removed.Contains(definitionKey);
    }

    /// <summary>
    /// Gets the loaded effective-value document version for one definition.
    /// </summary>
    /// <param name="definitionKey">Definition key.</param>
    /// <returns>The loaded version, or null when the definition has not been loaded.</returns>
    public long? GetLoadedVersion(string definitionKey)
    {
        lock (_projectionLock)
        {
            return _loadedVersionsByDefinitionKey.GetValueOrDefault(definitionKey);
        }
    }

    /// <summary>
    /// Gets the current reload state for this provider.
    /// </summary>
    /// <returns>The reload state.</returns>
    public ConfigurationRuntimeReloadState GetReloadState()
    {
        lock (_projectionLock)
        {
            return new ConfigurationRuntimeReloadState
            {
                IsProviderActive = accessor.ServiceProvider is not null,
                ReloadCount = _reloadCount,
                LastReloadedAt = _lastReloadedAt,
                LastReloadDuration = _lastReloadDuration,
                FailedReloadCount = _failedReloadCount,
                LastFailedAt = _lastFailedAt,
                LastFailureMessage = _lastFailureMessage
            };
        }
    }

    private void RecordReloadSuccess(TimeSpan elapsed)
    {
        lock (_projectionLock)
        {
            _reloadCount++;
            _lastReloadedAt = DateTimeOffset.UtcNow;
            _lastReloadDuration = elapsed;
            _lastFailureMessage = null;
        }
    }

    private void RecordReloadFailure(Exception exception)
    {
        lock (_projectionLock)
        {
            _failedReloadCount++;
            _lastFailedAt = DateTimeOffset.UtcNow;
            _lastFailureMessage = exception.Message;
        }
    }
}
