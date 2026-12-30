using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Services;

/// <summary>
/// Coordinates the focused MCP catalogs used by agent tools, MCP hosting, management, and connectivity.
/// </summary>
/// <remarks>
/// This type is the stable composition boundary for MCP consumers. Local server discovery, external
/// client lifetime, tool selection, and connectivity probing are implemented by separate owned services.
/// </remarks>
internal sealed class MonicaMcpCatalog : IAsyncDisposable
{
    private readonly LocalMcpServerCatalog _localCatalog;
    private readonly McpHostExposureState _exposureState;
    private readonly ExternalMcpProfileCatalog _externalProfileCatalog;
    private readonly ExternalMcpClientPool _externalClientPool;
    private readonly McpAgentToolSource _agentToolSource;
    private readonly McpConnectivityService _connectivityService;

    /// <summary>
    /// Creates the MCP composition boundary from code-defined servers and external client registrations.
    /// </summary>
    public MonicaMcpCatalog(
        LocalMcpServerCatalog localCatalog,
        McpHostExposureState exposureState,
        ExternalMcpProfileCatalog externalProfileCatalog,
        McpConnectivityService connectivityService,
        ExternalMcpClientFactory clientFactory,
        ILoggerFactory loggerFactory)
    {
        _localCatalog = localCatalog;
        _exposureState = exposureState;
        _externalProfileCatalog = externalProfileCatalog;
        _externalClientPool = new ExternalMcpClientPool(
            externalProfileCatalog,
            clientFactory,
            loggerFactory.CreateLogger<ExternalMcpClientPool>());
        _agentToolSource = new McpAgentToolSource(_localCatalog, _externalClientPool);
        _connectivityService = connectivityService;
    }

    /// <summary>
    /// Finds one active local MCP server entry by logical name.
    /// </summary>
    /// <returns>The local catalog entry, or <see langword="null"/> when no active server uses that name.</returns>
    internal LocalMcpServerEntry? FindLocalServer(string name)
    {
        return _localCatalog.Find(name);
    }

    /// <summary>Checks reserved MCP names without reading stores, discovering tools or making network calls.</summary>
    internal bool HasProtectedEntryName(string name) => _externalProfileCatalog.HasProtectedEntryName(name);

    /// <summary>
    /// Gets local and external MCP tools enabled for Monica agents.
    /// </summary>
    public Task<IReadOnlyList<AITool>> GetAgentToolsAsync(
        AgentCapabilityState state,
        CancellationToken cancellationToken = default)
    {
        return _agentToolSource.GetToolsAsync(state, cancellationToken);
    }

    /// <summary>
    /// Gets management metadata for local servers and external clients.
    /// </summary>
    public async Task<IReadOnlyList<McpCatalogEntryInfo>> GetEntriesAsync(
        AgentCapabilityState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var entries = _localCatalog.GetEntries(state, _exposureState.TryGetSnapshot()).ToList();
        var externalEntries = await _externalClientPool.GetEntriesAsync(cancellationToken);
        entries.AddRange(externalEntries.Select(entry => entry.ToInfo(state)));
        return entries;
    }

    /// <summary>
    /// Gets MCP management metadata in the shared capability shape.
    /// </summary>
    public async Task<IReadOnlyList<AgentCapabilityEntryInfo>> GetCapabilityEntriesAsync(
        AgentCapabilityState state,
        CancellationToken cancellationToken = default)
    {
        var entries = await GetEntriesAsync(state, cancellationToken);
        return entries.Select(McpCapabilityProjection.ToCapabilityInfo).ToList();
    }

    /// <summary>
    /// Tests connectivity or local readiness for one MCP catalog entry.
    /// </summary>
    public Task<McpConnectivityTestResult?> TestConnectivityAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        return _connectivityService.TestAsync(name, cancellationToken);
    }

    /// <summary>
    /// Tests a draft external profile without adding it to the cached client pool.
    /// </summary>
    public Task<McpConnectivityTestResult> TestExternalProfileAsync(
        ExternalMcpClientProfile profile,
        CancellationToken cancellationToken = default)
    {
        return _connectivityService.TestExternalAsync(profile, cancellationToken);
    }

    /// <summary>
    /// Invalidates cached external tools and disposes every client created for the previous snapshot.
    /// </summary>
    public Task InvalidateExternalEntriesAsync(CancellationToken cancellationToken = default)
    {
        return _externalClientPool.InvalidateAsync(cancellationToken);
    }

    /// <summary>Retires the cached external snapshot and discovers the currently persisted profiles.</summary>
    internal async Task ReloadExternalEntriesAsync(CancellationToken cancellationToken = default)
    {
        await _externalClientPool.InvalidateAsync(cancellationToken);
        await _externalClientPool.GetEntriesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        return _externalClientPool.DisposeAsync();
    }
}
