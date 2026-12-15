using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Monica.WebApi.Swagger.Abstractions;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Current indexing state of one independent OpenAPI document.</summary>
public enum SwaggerDocumentStatus { Unloaded, Loading, Ready, Failed }

/// <summary>Immutable snapshot published at each document state transition.</summary>
public sealed record SwaggerDocumentSnapshot(string Name, SwaggerDocumentStatus Status,
    long ElapsedMs = 0, string? ErrorMessage = null, DateTimeOffset? IndexedAtUtc = null, SwaggerDocumentModel? Document = null);

/// <summary>Caches startup document projections for all circuits until explicit refresh.</summary>
public sealed class SwaggerCrossDocumentIndex
{
    private readonly ISwaggerDocumentProvider _provider;
    private readonly SwaggerDocumentProjector _projector;
    private readonly CancellationToken _shutdown;
    private readonly Dictionary<string, Entry> _entries;
    private readonly Entry[] _ordered;
    private volatile IReadOnlyList<SwaggerDocumentSnapshot> _snapshots;
    // Leave room for the interactive circuit and HTTP requests during a cold overview load.
    private readonly SemaphoreSlim _generators = new(Math.Clamp(Environment.ProcessorCount - 2, 2, 8));

    /// <summary>Initializes unloaded entries from the provider's canonical document names.</summary>
    public SwaggerCrossDocumentIndex(ISwaggerDocumentProvider provider, SwaggerDocumentProjector projector, IHostApplicationLifetime lifetime)
    {
        _provider = provider;
        _projector = projector;
        _shutdown = lifetime.ApplicationStopping;
        _entries = provider.DocumentNames.ToDictionary(name => name, name => new Entry(name), StringComparer.OrdinalIgnoreCase);
        _ordered = _entries.Values.ToArray();
        _snapshots = Capture();
    }

    /// <summary>Canonical document choices, preserving provider order.</summary>
    public IReadOnlyList<string> DocumentNames => _provider.DocumentNames;

    /// <summary>Notifies circuit subscribers of an immutable entry change. Callbacks may run outside the circuit.</summary>
    public event Action? Changed;

    /// <summary>Gets the current snapshots without starting any document generation.</summary>
    public IReadOnlyList<SwaggerDocumentSnapshot> Snapshots => _snapshots;

    internal SwaggerDocumentSnapshot? GetSnapshot(string? name) =>
        name is not null && _entries.TryGetValue(name, out var entry) ? entry.Snapshot : null;

    // The host owns the producers across prerender and circuit creation. Null selects the overview.
    internal void StartLoading(string? name) => Start(name, false);

    /// <summary>Loads a document once. Caller cancellation stops waiting for the host-owned producer.</summary>
    public Task<SwaggerDocumentSnapshot> LoadDocumentAsync(string name, bool forceRefresh = false, CancellationToken cancellationToken = default) =>
        Start(name, forceRefresh)[0].WaitAsync(cancellationToken);

    /// <summary>Loads missing documents with bounded concurrency. Failures are isolated to their snapshots.</summary>
    public Task EnsureAllLoadedAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(Start(null, false)).WaitAsync(cancellationToken);

    /// <summary>Regenerates all documents, coalescing concurrent refresh requests per document.</summary>
    public Task RefreshAllAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(Start(null, true)).WaitAsync(cancellationToken);

    private Task<SwaggerDocumentSnapshot>[] Start(string? name, bool forceRefresh)
    {
        var entries = name is null ? _ordered : [_entries[name]];
        var tasks = new Task<SwaggerDocumentSnapshot>[entries.Length];
        var changed = false;
        lock (_entries)
        {
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry.Load is null || forceRefresh && entry.Load.IsCompleted)
                {
                    entry.Snapshot = new(entry.Name, SwaggerDocumentStatus.Loading);
                    entry.Load = Task.Run(() => GenerateAsync(entry), CancellationToken.None);
                    changed = true;
                }
                tasks[i] = entry.Load;
            }
            if (changed) _snapshots = Capture();
        }
        if (changed) Changed?.Invoke();
        return tasks;
    }

    private IReadOnlyList<SwaggerDocumentSnapshot> Capture() =>
        _ordered.Select(entry => entry.Snapshot).ToImmutableArray();

    private async Task<SwaggerDocumentSnapshot> GenerateAsync(Entry entry)
    {
        await _generators.WaitAsync();
        var start = Stopwatch.GetTimestamp();
        SwaggerDocumentSnapshot snapshot;
        try
        {
            var document = await _provider.GetDocumentAsync(entry.Name, _shutdown);
            var model = await _projector.ProjectAsync(entry.Name, document, _shutdown);
            snapshot = new(entry.Name, SwaggerDocumentStatus.Ready, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                IndexedAtUtc: DateTimeOffset.UtcNow, Document: model);
        }
        catch (Exception exception)
        {
            snapshot = new(entry.Name, SwaggerDocumentStatus.Failed, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                exception.Message, DateTimeOffset.UtcNow);
        }
        finally
        {
            _generators.Release();
        }
        lock (_entries)
        {
            entry.Snapshot = snapshot;
            _snapshots = Capture();
        }
        Changed?.Invoke();
        return snapshot;
    }

    private sealed class Entry(string name)
    {
        public string Name { get; } = name;
        public volatile SwaggerDocumentSnapshot Snapshot = new(name, SwaggerDocumentStatus.Unloaded);
        public Task<SwaggerDocumentSnapshot>? Load;
    }
}

