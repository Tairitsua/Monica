# MCP hosting and external tools

`AddMcp()` discovers `McpServer<TSelf>` classes in the host's type-discovery scope and manages external HTTP MCP clients (bringing in AI and XML documentation modules). For class and file skills, see [runtime skills](runtime-skills.md).

## Host a local MCP server

Derive from `McpServer<TSelf>`, set `TransportKind` (`Http` or `Stdio`), and mark tool methods with `[SkillTool]`:

```csharp
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;
using Monica.Core.Skills.Annotations;

public sealed class OperationsMcpServer : McpServer<OperationsMcpServer>
{
    public override McpServerDefinition Definition { get; } =
        new("operations", "Read-only operational tools");

    public override McpServerTransportKind TransportKind => McpServerTransportKind.Http;

    [SkillTool(Name = "ping", Description = "Checks that the tool endpoint is reachable.")]
    public string Ping() => "pong";
}

builder.AddMonica(monica =>
{
    monica.AddMcp(options => options.ExposeToolErrorDetail = false)
        .RequireHttpAuthorization("McpClients");
});
```

- **HTTP mapping:** maps stateless Streamable HTTP at `/mcp/{serverName}` (customize via `ConfigureMcpHttpEndpoint(...)`; requires Web host `UseMonica()` / `MapMonica()`). `RequireHttpAuthorization(policyName)` protects the endpoint; `ExposeToolErrorDetail` defaults to `true`—disable it when exception details must stay internal.
- **Manual mode (`Application:AutonomousWork = false`):** both HTTP and stdio transports stay admitted as explicit input transports without starting background workloads.
- **Skill-backed MCP servers:** `Skill<TSelf>` can declare `McpServerDefinition` with an independent persisted exposure toggle (`McpHostExposureActive` reflects startup capture; changing exposure requires host restart).

## Connect external HTTP MCP clients

Register code-defined external servers with an absolute HTTP(S) URL:

```csharp
builder.AddMonica(monica =>
{
    monica.AddMcp()
        .AddMcpClient(
            "catalog",
            "Catalog search tools",
            builder.Configuration["Mcp:CatalogEndpoint"]
                ?? throw new InvalidOperationException("MCP endpoint is required."));
});
```

- **Runtime profiles & headers:** `McpFacade.SaveExternalProfileAsync` / `DeleteExternalProfileAsync` persist user-defined external profiles in `ModuleMcpOption.ExternalMcpClientProfileStoreFilePath` (default `monica_data/ai/external_mcp_clients.json`, independent of `ModuleAIOption.StorageRootPath`) and cannot overwrite code-defined or local entries. External profile headers are stored as connection config (not write-only like provider API keys); treat Copy MCP configuration output as credential-bearing.
- **Unreadable profile store:** a store file that exists but is not valid JSON is never read as an empty list and never overwritten. While it stays unreadable, `IExternalMcpClientProfileStore` operations throw `InvalidDataException` naming the file: the capability management read and profile saves and deletes fail, and with MCP enabled each chat turn fails with the same message instead of running without the external tools. Restore the file from a backup, or remove it to start with an empty profile list.
- **Interrupted save:** each save writes a temporary file next to the store file and then replaces the store file, so an interrupted save leaves the previous document intact and at most a leftover `*.tmp` file, which can be removed.
- **Connectivity checks:** `McpFacade.TestConnectivityAsync(name)` and `TestExternalProfileAsync(profile)` probe HTTP servers and list tools (stdio and local HTTP without an absolute display URL report in-process readiness only).
- **Skill-pack export:** `McpFacade.ExportSkillPack(serverName, endpointUrl, targetRoot)` exports a local/skill-backed HTTP server to a target directory on the host filesystem without overwriting existing directories (external clients and stdio servers cannot be exported).

## Troubleshooting

- **Hosted server missing:** check type discovery, author enablement, required modules, `TransportKind`, saved MCP exposure/restart state, and `MapMonica()`.
- **Remote tools missing:** check profile discovery errors and access gates in `/ai/capabilities/mcp` (`AgentCapabilityFacade.GetManagementInfoAsync()`), then run `TestConnectivityAsync`.
- **Capability management page, profile save, or chat turn fails with `InvalidDataException` naming the profile store file:** the store file is not valid JSON. Recover as described under [Unreadable profile store](#connect-external-http-mcp-clients), then reload `/ai/capabilities/mcp`.
