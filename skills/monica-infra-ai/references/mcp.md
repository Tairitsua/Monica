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

// Configure authentication separately.
builder.Services.AddAuthorization(options =>
    options.AddPolicy("McpClients", policy => policy.RequireAuthenticatedUser()));

builder.AddMonica(monica =>
{
    monica.AddMcp().RequireHttpAuthorization("McpClients");
});
```

- **Hosting:** independent servers default on; client-only hosts have no local transports. Web hosts map `/mcp/{serverName}` (`ConfigureMcpHttpEndpoint(...)`). Multi-server HTTP requires default stateless mode (SDK 1.2.0 stateful sessions are not partitioned by server name).
- **Authorization:** exposed HTTP requires `RequireHttpAuthorization()` (ASP.NET Core default policy), `RequireHttpAuthorization(policyName)` (registered named policy), or `AllowAnonymousHttp()` (bypasses `FallbackPolicy`; warns with server names). Missing choice/policy fails startup. Install authentication/authorization middleware between `UseMonica()` and `MapMonica()` unless Monica's auth modules install it.
- **Skill exposure:** explicit persisted opt-in (`EnabledByDefault` removed). Changes require restart; `McpHostExposureActive` reports actual exposure. Async startup fails for corrupt/unreadable Skill MCP state. Manual mode (`Application:AutonomousWork = false`) retains capture and HTTP/stdio input.
- **Routing:** unknown/unexposed names never reach the MCP handshake; normal requests return 404 unless another endpoint, fallback policy, or middleware handles them.
- **Error details:** `ExposeToolErrorDetail` defaults to `false`; explicit MCP exceptions still surface. Opt in only for trusted clients.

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
- **Connectivity checks:** `McpFacade.TestConnectivityAsync(name)` and `TestExternalProfileAsync(profile)` probe HTTP servers and list tools (stdio and local HTTP without an absolute display URL report in-process readiness only). Unexposed local entries report failure.
- **Skill-pack export:** `McpFacade.ExportSkillPack(serverName, endpointUrl, targetRoot)` exports a local/skill-backed HTTP server to a target directory on the host filesystem without overwriting existing directories (external clients and stdio servers cannot be exported).

## Troubleshooting

- **Hosted server missing:** check type discovery, author enablement, required modules, `TransportKind`, saved MCP exposure/restart state, and `MapMonica()`.
- **Remote tools missing:** check profile discovery errors and access gates in `/ai/capabilities/mcp` (`AgentCapabilityFacade.GetManagementInfoAsync()`), then run `TestConnectivityAsync`.
