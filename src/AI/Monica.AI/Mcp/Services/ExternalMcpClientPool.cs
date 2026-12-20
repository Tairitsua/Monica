using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Services;

internal sealed class ExternalMcpClientPool : IAsyncDisposable
{
    private readonly ExternalMcpProfileCatalog _profileCatalog;
    private readonly ExternalMcpClientFactory _clientFactory;
    private readonly ILogger<ExternalMcpClientPool> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedEntries? _cachedEntries;
    private IReadOnlyList<McpClient> _cachedClients = [];
    private volatile bool _disposed;

    internal ExternalMcpClientPool(
        ExternalMcpProfileCatalog profileCatalog,
        ExternalMcpClientFactory clientFactory,
        ILogger<ExternalMcpClientPool> logger)
    {
        _profileCatalog = profileCatalog;
        _clientFactory = clientFactory;
        _logger = logger;
    }

    internal async Task<IReadOnlyList<ExternalMcpClientEntry>> GetEntriesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_cachedEntries is { } cached && cached.Matches(_profileCatalog.Current))
            return cached.Entries;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var settings = _profileCatalog.Current;
            if (_cachedEntries is { } existing && existing.Matches(settings))
                return existing.Entries;

            var profiles = _profileCatalog.GetProfiles(settings);
            var discovered = await DiscoverAsync(profiles, cancellationToken);
            var previous = _cachedClients;
            _cachedClients = discovered.Clients;
            _cachedEntries = new CachedEntries(settings, discovered.Entries);
            await DisposeClientsAsync(previous);
            return discovered.Entries;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<McpClient> clients;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _cachedEntries = null;
            clients = _cachedClients;
            _cachedClients = [];
        }
        finally
        {
            _gate.Release();
        }

        await DisposeClientsAsync(clients);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<McpClient> clients;
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cachedEntries = null;
            clients = _cachedClients;
            _cachedClients = [];
        }
        finally
        {
            _gate.Release();
        }

        await DisposeClientsAsync(clients);
    }

    private async Task<DiscoverySnapshot> DiscoverAsync(
        IReadOnlyList<ExternalMcpClientProfile> profiles,
        CancellationToken cancellationToken)
    {
        var entries = new List<ExternalMcpClientEntry>();
        var clients = new List<McpClient>();
        try
        {
            foreach (var profile in profiles)
            {
                McpClient? client = null;
                try
                {
                    client = await _clientFactory.CreateAsync(profile, cancellationToken);
                    var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
                    clients.Add(client);
                    client = null;
                    entries.Add(new ExternalMcpClientEntry(profile, tools.ToList(), null));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (client is not null)
                    {
                        await DisposeClientAsync(client);
                    }

                    throw;
                }
                catch (Exception ex)
                {
                    if (client is not null)
                    {
                        await DisposeClientAsync(client);
                    }

                    _logger.LogWarning("Tool discovery failed for MCP client {Name} ({ErrorType}).", profile.Name, ex.GetType().Name);
                    entries.Add(new ExternalMcpClientEntry(profile, [], profile.Headers.Count > 0 || profile.CannotReadHeaders
                        ? "MCP connection failed. Check the endpoint and protected headers." : ex.Message));
                }
            }

            return new DiscoverySnapshot(entries, clients);
        }
        catch
        {
            await DisposeClientsAsync(clients);
            throw;
        }
    }

    private async Task DisposeClientsAsync(IEnumerable<McpClient> clients)
    {
        foreach (var client in clients)
        {
            await DisposeClientAsync(client);
        }
    }

    private async Task DisposeClientAsync(McpClient client)
    {
        try
        {
            await client.DisposeAsync();
        }
        catch (Exception ex)
        {
            // The retired client cannot make a committed profile write or another row's discovery fail.
            _logger.LogWarning(ex, "Failed to dispose a retired external MCP client.");
        }
    }

    private sealed record CachedEntries(OptionsMcpClients Settings, IReadOnlyList<ExternalMcpClientEntry> Entries)
    {
        // A configuration reload can also be caused by an unrelated catalog switch.
        public bool Matches(OptionsMcpClients current) =>
            ReferenceEquals(Settings, current) || Settings.Profiles.SequenceEqual(current.Profiles);
    }

    private sealed record DiscoverySnapshot(
        IReadOnlyList<ExternalMcpClientEntry> Entries,
        IReadOnlyList<McpClient> Clients);
}
