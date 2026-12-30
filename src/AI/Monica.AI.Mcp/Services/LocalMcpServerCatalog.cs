using System.Collections.Frozen;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.AI.Skills.Internal.ModuleCatalog;
using Monica.AI.Skills;
using Monica.AI.Skills.Internal;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.Modules;
using MonicaMcpServer = Monica.AI.Mcp.Abstractions.McpServer;

namespace Monica.AI.Mcp.Services;

internal sealed class LocalMcpServerCatalog
{
    private readonly Lazy<IReadOnlyList<LocalMcpServerEntry>> _entries;
    private readonly FrozenSet<string> _protectedNames;

    public LocalMcpServerCatalog(
        IEnumerable<MonicaMcpServer> localServers,
        ToolCatalog catalog,
        ILoadedModuleCatalog loadedModules,
        IXmlDocumentationService xmlDocumentationService,
        IOptions<ModuleMcpOption> options,
        IServiceProvider serviceProvider,
        ILogger<LocalMcpServerCatalog> logger)
    {
        var serverDefinitions = localServers.ToList();
        _protectedNames = serverDefinitions.Select(server => server.Definition.Name)
            .Concat(options.Value.Publications.Select(p => p.Server.Name))
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        _entries = new Lazy<IReadOnlyList<LocalMcpServerEntry>>(() => BuildEntries(
            serverDefinitions,
            catalog,
            loadedModules.GetLoadedModuleTypes(),
            options.Value,
            serviceProvider,
            xmlDocumentationService,
            logger));
    }

    internal bool HasLocalOrSkillCandidates => Entries.Count > 0;

    internal bool HasHttpCandidates => Entries.Any(entry => entry.TransportKind == McpServerTransportKind.Http);

    internal IReadOnlyList<LocalMcpServerEntry> Entries => _entries.Value;

    // Names are reserved by their definitions even when the corresponding server is not exposed.
    internal bool HasProtectedEntryName(string name) => _protectedNames.Contains(name);

    internal McpHostExposureSnapshot BuildExposureSnapshot(bool httpEndpointsMapped)
    {
        var enabled = Entries;
        var httpServers = httpEndpointsMapped
            ? enabled.Where(entry => entry.TransportKind == McpServerTransportKind.Http)
                .ToFrozenDictionary(entry => entry.Definition.Name, StringComparer.OrdinalIgnoreCase)
            : McpHostExposureSnapshot.Empty.HttpServers;
        var stdioServers = enabled.Where(entry => entry.TransportKind == McpServerTransportKind.Stdio)
            .ToImmutableArray();
        if (httpServers.Count == 0 && stdioServers.IsEmpty)
        {
            return McpHostExposureSnapshot.Empty;
        }

        ValidateUniqueToolNames(stdioServers, "stdio MCP server");
        return new McpHostExposureSnapshot(
            httpServers,
            stdioServers,
            stdioServers.IsEmpty ? null : CreateAggregateStdioImplementation(stdioServers),
            CreateAggregateInstructions(stdioServers),
            stdioServers.SelectMany(entry => entry.Tools).Select(tool => tool.SdkTool).ToImmutableArray());
    }

    internal IReadOnlyList<Microsoft.Extensions.AI.AITool> GetAgentTools(AgentCapabilityState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Entries
            .Where(entry => entry.IsLocalToolEnabled
                            && state.IsEntryEnabled(AgentCapabilityKind.Mcp, entry.Definition.Name))
            .SelectMany(entry => entry.Tools)
            .Select(tool => tool.AgentTool)
            .OfType<Microsoft.Extensions.AI.AITool>()
            .ToList();
    }

    internal IReadOnlyList<McpCatalogEntryInfo> GetEntries(
        AgentCapabilityState state,
        McpHostExposureSnapshot? exposure)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Entries.Select(entry => entry.ToInfo(state, exposure?.IsServerExposed(entry.Definition.Name))).ToList();
    }

    internal LocalMcpServerEntry? Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Entries.FirstOrDefault(entry =>
            string.Equals(entry.Definition.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<LocalMcpServerEntry> BuildEntries(
        IReadOnlyList<MonicaMcpServer> servers,
        ToolCatalog catalog,
        IReadOnlySet<Type> loadedModuleTypes,
        ModuleMcpOption options,
        IServiceProvider serviceProvider,
        IXmlDocumentationService xmlDocumentationService,
        ILogger logger)
    {
        var activeServers = servers
            .Where(server => IsActive(server, loadedModuleTypes, logger))
            .OrderBy(server => server.Definition.Name, StringComparer.Ordinal)
            .ToList();
        ValidateUniqueNames(servers.Select(s => s.Definition.Name)
            .Concat(options.Publications.Select(p => p.Server.Name)), "MCP server");

        var entries = activeServers.Select(server =>
        {
            var tools = ToolMethod.Discover(server.GetType(), server, server.SerializerOptions, xmlDocumentationService)
                .Select(method =>
                {
                    var id = $"{server.Definition.Name}.{method.Name}";
                    var function = catalog.Bind(method.Function, server.Definition.Name, id, method.Name,
                        server: server.Definition.Name);
                    var entry = new ToolManifestEntry(id, method.Name, ToolOrigin.Server, server.Definition.Name,
                        method.Method.Name, ToolDisposition.Published, Description: function.Description,
                        InputSchema: function.JsonSchema, OutputSchema: function.ReturnJsonSchema);
                    return new PublishedTool(entry, function);
                }).OrderBy(t => t.Entry.Name, StringComparer.Ordinal).ToArray();
            return LocalMcpServerEntry.Create(server.Definition, McpCatalogSourceKind.LocalServer,
                server.TransportKind, server.IsLocalToolEnabled, options, tools,
                new ToolManifest(server.Definition.Name, tools.Select(t => t.Entry).ToArray()), serviceProvider);
        }).ToList();

        foreach (var (server, selection) in options.Publications)
        {
            var publication = catalog.Compose(server.Name, selection, mcp: true);
            var selected = publication.Skills.Select(skill =>
                LocalMcpServerEntry.PublishSkill(server.Name, skill, publication.Tools)).ToArray();
            var description = server with { Instructions = string.Join("\n\n", selected.Select(s => s.Instructions)) };
            entries.Add(LocalMcpServerEntry.Create(description, McpCatalogSourceKind.Publication,
                McpServerTransportKind.Http, false, options, publication.Tools, publication.Manifest, serviceProvider)
                with { Skills = selected });
        }
        return entries.ToImmutableArray();
    }

    private static bool IsActive(
        MonicaMcpServer server,
        IReadOnlySet<Type> loadedModuleTypes,
        ILogger logger)
    {
        if (!server.IsEnabled)
        {
            logger.LogDebug("Skipping disabled MCP server '{McpServerName}'.", server.Definition.Name);
            return false;
        }

        return HasRequiredModules(
            server.Definition.Name,
            "MCP server",
            server.RequiredModules,
            loadedModuleTypes,
            logger);
    }

    private static bool HasRequiredModules(
        string name,
        string capabilityKind,
        IReadOnlySet<Type> requiredModules,
        IReadOnlySet<Type> loadedModuleTypes,
        ILogger logger)
    {
        var missing = requiredModules.Where(required => !loadedModuleTypes.Contains(required)).ToList();
        if (missing.Count == 0)
        {
            return true;
        }

        logger.LogDebug(
            "Skipping {CapabilityKind} '{CapabilityName}' because required modules are not loaded: {RequiredModules}.",
            capabilityKind,
            name,
            string.Join(", ", missing.Select(static module => module.Name)));
        return false;
    }

    private static void ValidateUniqueNames(IEnumerable<string> names, string entryKind)
    {
        var duplicateNames = names
            .GroupBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (duplicateNames.Count > 0)
        {
            throw new InvalidOperationException(
                $"Duplicate {entryKind} names are not allowed: {string.Join(", ", duplicateNames)}.");
        }
    }

    private static void ValidateUniqueToolNames(IReadOnlyList<LocalMcpServerEntry> entries, string namespaceKind)
    {
        var duplicateNames = entries
            .SelectMany(entry => entry.Tools)
            .GroupBy(tool => tool.Name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        if (duplicateNames.Count == 0)
        {
            return;
        }

        var details = duplicateNames.Select(name =>
        {
            var servers = entries
                .Where(entry => entry.Tools.Any(tool => string.Equals(tool.Name, name, StringComparison.Ordinal)))
                .Select(entry => entry.Definition.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(server => server, StringComparer.OrdinalIgnoreCase);
            return $"{name} ({string.Join(", ", servers)})";
        });
        throw new InvalidOperationException(
            $"Duplicate {namespaceKind} tool names are not allowed because the transport exposes one aggregate tool namespace. "
            + "Use HTTP transport for per-server URLs or rename the duplicate tools: "
            + string.Join("; ", details) + ".");
    }

    private static McpServerDefinition CreateAggregateStdioImplementation(IReadOnlyList<LocalMcpServerEntry> entries)
    {
        return entries.Count == 1
            ? entries[0].Definition
            : new McpServerDefinition("monica-mcp-stdio", "Aggregated stdio MCP tools exposed by Monica.")
            {
                Title = "Monica MCP Stdio"
            };
    }

    private static string? CreateAggregateInstructions(IReadOnlyList<LocalMcpServerEntry> entries)
    {
        var instructions = entries
            .Select(entry => entry.Definition.Instructions)
            .Where(instruction => !string.IsNullOrWhiteSpace(instruction))
            .ToList();
        return instructions.Count == 0
            ? null
            : string.Join(Environment.NewLine + Environment.NewLine, instructions);
    }
}
