using System.Collections.Immutable;
using System.Text.Json;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.AgentCapabilities.Services;
using Monica.AI.Mcp.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.Internal;
using ModelContextProtocol.Server;
using Monica.Modules;

namespace Monica.AI.Mcp.Internal;

internal sealed record LocalMcpServerEntry(
    McpServerDefinition Definition,
    ToolManifest Manifest,
    McpCatalogSourceKind SourceKind,
    McpServerTransportKind TransportKind,
    bool IsLocalToolEnabled,
    string HttpEndpointPath,
    string? HttpDisplayUrl,
    ImmutableArray<McpServerToolDescriptor> Tools)
{
    internal IReadOnlyList<PublishedSkill> Skills { get; init; } = [];

    internal sealed record PublishedSkill(string Name, string Instructions, IReadOnlyList<McpServerResource> Resources);

    internal static PublishedSkill PublishSkill(string server, RuntimeSkill skill, IReadOnlyList<PublishedTool> tools)
    {
        var definition = skill.Skill.Definition;
        var mappings = tools.Where(t => t.SkillName == definition.Name)
            .Select(t => $"{t.Entry.Id} = {t.Entry.Name}");
        var instructions = string.Join("\n", new[] { $"{definition.Name}: {definition.Instructions}" }.Concat(mappings));
        var resources = skill.Resources.Select(resource =>
        {
            var function = skill.Resource(resource, server);
            async Task<string> ReadAsync(CancellationToken ct)
            {
                var result = await function.InvokeAsync(cancellationToken: ct);
                return result switch
                {
                    JsonElement { ValueKind: JsonValueKind.String } text => text.GetString()!,
                    JsonElement json => json.GetRawText(),
                    _ => JsonSerializer.Serialize(result, function.JsonSerializerOptions)
                };
            }

            return McpServerResource.Create(ReadAsync, new McpServerResourceCreateOptions
            {
                Name = $"{definition.Name}.{resource.Name}",
                Description = resource.Description,
                UriTemplate = $"skill:///{Uri.EscapeDataString(definition.Name)}/{Uri.EscapeDataString(resource.Name)}"
            });
        }).ToArray();
        return new(definition.Name, instructions, resources);
    }

    internal static LocalMcpServerEntry Create(McpServerDefinition definition, McpCatalogSourceKind source,
        McpServerTransportKind transport, bool local, ModuleMcpOption options,
        IReadOnlyList<PublishedTool> tools, ToolManifest manifest, IServiceProvider services)
    {
        var descriptors = tools.Select(tool =>
        {
            var function = tool.Function;
            var output = function.ReturnJsonSchema;
            var structured = output is { ValueKind: JsonValueKind.Object } schema &&
                schema.TryGetProperty("type", out var type) && type.ValueEquals("object");
            var sdk = McpServerTool.Create(function, new McpServerToolCreateOptions
            {
                Services = services,
                Name = tool.Entry.Name,
                Description = function.Description,
                ReadOnly = tool.Entry.ReadOnly,
                UseStructuredContent = structured,
                OutputSchema = structured ? output : null,
                SerializerOptions = function.JsonSerializerOptions
            });
            return new McpServerToolDescriptor(tool.Entry.Name, function.Description, sdk,
                local ? function : null, tool.Entry.Permission, tool.SkillName);
        }).ToImmutableArray();
        return new LocalMcpServerEntry(definition, manifest, source, transport, local,
            ResolveHttpEndpointPath(transport, options.McpHttpEndpointPath, definition.Name),
            ResolveHttpDisplayUrl(transport, options.McpHttpDisplayUrl, definition.Name), descriptors);
    }

    internal McpCatalogEntryInfo ToInfo(AgentCapabilityState state, bool? hostExposureActive)
    {
        var catalogEnabled = state.McpEnabled;
        var entryEnabled = state.IsEntryEnabled(AgentCapabilityKind.Mcp, Definition.Name);
        var disabledReason = McpCapabilityProjection.ResolveDisabledReason(
            IsLocalToolEnabled, catalogEnabled, entryEnabled);
        var isAgentToolEnabled = disabledReason is null;

        return new McpCatalogEntryInfo(
            Definition.Name,
            Definition.Description,
            SourceKind,
            TransportKind,
            TransportKind == McpServerTransportKind.Http ? HttpEndpointPath : null,
            TransportKind == McpServerTransportKind.Http ? HttpDisplayUrl : null,
            null,
            false,
            null,
            IsLocalToolEnabled,
            catalogEnabled,
            entryEnabled,
            disabledReason,
            Tools.Select(tool => new McpCatalogToolInfo(
                tool.Name,
                tool.Description,
                isAgentToolEnabled,
                AgentCapabilitySchemaParser.FormatSchema(tool.SdkTool.ProtocolTool.InputSchema))).ToList())
        {
            HostExposureActive = hostExposureActive
        };
    }

    private static string ResolveHttpEndpointPath(
        McpServerTransportKind transportKind,
        string httpEndpointPath,
        string serverName)
    {
        return transportKind == McpServerTransportKind.Http
            ? ModuleMcpOption.CreateHttpEndpointPath(httpEndpointPath, serverName)
            : httpEndpointPath;
    }

    private static string? ResolveHttpDisplayUrl(
        McpServerTransportKind transportKind,
        string? httpDisplayUrl,
        string serverName)
    {
        return transportKind == McpServerTransportKind.Http
            ? ModuleMcpOption.CreateHttpDisplayUrl(httpDisplayUrl, serverName)
            : httpDisplayUrl;
    }
}
