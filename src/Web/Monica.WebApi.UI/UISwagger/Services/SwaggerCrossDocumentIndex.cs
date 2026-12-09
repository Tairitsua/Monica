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

    /// <summary>Initializes unloaded entries from the provider's canonical document names.</summary>
    public SwaggerCrossDocumentIndex(ISwaggerDocumentProvider provider, SwaggerDocumentProjector projector, IHostApplicationLifetime lifetime)
    {
        _provider = provider;
        _projector = projector;
        _shutdown = lifetime.ApplicationStopping;
        _entries = provider.DocumentNames.ToDictionary(name => name, name => new Entry(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Canonical document choices, preserving provider order.</summary>
    public IReadOnlyList<string> DocumentNames => _provider.DocumentNames;

    /// <summary>Notifies circuit subscribers of an immutable entry change. Callbacks may run outside the circuit.</summary>
    public event Action? Changed;

    /// <summary>Gets the current snapshots without starting any document generation.</summary>
    public IReadOnlyList<SwaggerDocumentSnapshot> Snapshots => _entries.Values.Select(entry => entry.Snapshot).ToArray();

    /// <summary>Loads a document once, sharing any in-flight generation. Caller cancellation stops waiting, not the host-owned producer.</summary>
    public Task<SwaggerDocumentSnapshot> LoadDocumentAsync(string name, bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        var entry = _entries[name];
        lock (entry)
        {
            if (entry.Load is { } running && !running.IsCompleted)
                return running.WaitAsync(cancellationToken);
            if (!forceRefresh && entry.Snapshot.Status != SwaggerDocumentStatus.Unloaded)
                return Task.FromResult(entry.Snapshot);
            entry.Snapshot = new(entry.Name, SwaggerDocumentStatus.Loading);
            entry.Load = Task.Run(() => GenerateAsync(entry), CancellationToken.None);
            return entry.Load.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Loads unloaded documents concurrently. An ordinary failure is isolated to its document snapshot.</summary>
    public async Task EnsureAllLoadedAsync(CancellationToken cancellationToken = default) =>
        await Task.WhenAll(DocumentNames.Select(name => LoadDocumentAsync(name, cancellationToken: cancellationToken)));

    /// <summary>Regenerates all documents, coalescing concurrent refresh requests per document.</summary>
    public async Task RefreshAllAsync(CancellationToken cancellationToken = default) =>
        await Task.WhenAll(DocumentNames.Select(name => LoadDocumentAsync(name, true, cancellationToken)));

    private async Task<SwaggerDocumentSnapshot> GenerateAsync(Entry entry)
    {
        Changed?.Invoke();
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
        entry.Snapshot = snapshot;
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

