# MCP hosting and external tools

Grant `Mcp.View` for catalog reads and `Mcp.Manage` for connection details, profile changes, probes and skill-pack export. Read-only projections omit external headers and endpoint details. HTTP clients need [endpoint access](../../monica-infra-web/references/access-control.md) through `Mcp.Invoke`.

`AddMcp()` discovers `McpServer<TSelf>` classes in the host's type-discovery scope and manages external HTTP clients. It includes AI and XML documentation. For class and file skills, see [runtime skills](runtime-skills.md).

## Host a local MCP server

Derive from `McpServer<TSelf>`, choose `Http` or `Stdio`, and mark tool methods with `[SkillTool]`.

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
```

In the web host, configure authentication and apply a policy to the HTTP group. Call `app.UseMonica()` and `app.MapMonica()` after building the host.

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("McpClients", policy => policy.RequireAuthenticatedUser()));

builder.AddMonica(monica =>
{
    monica.AddMcp();
    monica.AddAuthorization(a => a.For(McpPermissions.Invoke).RequirePolicy("McpClients"));
});
```

- Independent servers default on. Client-only hosts have no local transports. Web hosts map `/mcp/{serverName}`. Use `ConfigureMcpHttpEndpoint(...)` to customize the base path. Multiple HTTP servers require `McpHttpStateless = true`, the default.
- Missing rules deny access even if the caller can open the workbench. A deliberately public HTTP group requires explicit `AllowAnonymous()` on `Mcp.Invoke`.
- External skill servers are off by default. With `AI.Manage`, use `AgentCapabilityFacade.SetSkillMcpServerEnabledAsync` to persist the choice for the next startup. The skill's required modules must be present. Check `McpHostExposureActive` for actual exposure. Corrupt or unreadable state fails startup. Manual mode (`Application:AutonomousWork = false`) still reads exposure state and accepts selected HTTP/stdio input.
- Unknown or unexposed names normally return 404 before the handshake. Other middleware or fallback policies can handle these paths.
- `ExposeToolErrorDetail` defaults to `false`. Explicit MCP exceptions still surface. Opt in only for trusted clients.

## Connect external HTTP MCP clients

Register code-defined external servers with an absolute HTTP(S) URL.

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

- `ModuleMcpOption.ExternalMcpClientProfileStoreFilePath` defaults to `monica_data/ai/external_mcp_clients.json` independently of `ModuleAIOption.StorageRootPath`. Headers are stored as connection settings. Protect the profile directory and treat copied MCP configuration as credential-bearing.
- `McpFacade.TestConnectivityAsync(name)` and `TestExternalProfileAsync(profile)` probe HTTP servers and list tools. Stdio and local HTTP without an absolute display URL report in-process readiness only. Unexposed local entries fail.
- With `Mcp.Manage`, await `McpFacade.ExportSkillPackAsync(serverName, endpointUrl, targetRoot)` and check the result. Only local or skill-backed HTTP servers can be exported. The target skill directory must not exist.

### Profile storage and recovery

- Only a missing file or parent directory means an empty store. Use PascalCase JSON with integer `Version` set to 1 and a `Profiles` array.
- Invalid syntax or structure, invalid headers, blank or duplicate names after case-insensitive trimming, invalid enum values and persisted `Origin: Code` fail with `InvalidDataException`. Save and delete validate the existing file first. Repair corrupt storage before retrying.
- A valid row with a bad connection remains editable with `DiscoveryError` and no tools. Supply an absolute HTTP(S) endpoint, name, description, valid headers and transport, user origin and timeout of at least one second. Each save normalizes only the submitted row. Local definitions and code-defined clients reserve their names even if hidden. A persisted collision fails discovery.
- Use storage supporting atomic same-directory replacement and a persistent sibling `.lock` file for coordination. Never delete the lock file to force a write.

### Commands, queries and explicit reload

| API | Result and behavior |
| --- | --- |
| `McpFacade.SaveExternalProfileAsync(profile)` | Commit and return the normalized profile, invalidate cached clients and leave capability gates unchanged. |
| `McpFacade.DeleteExternalProfileAsync(name)` | Delete the profile, invalidate clients and remove its override. An Ok result with a message means deletion committed but cleanup failed. Retry just `IAgentCapabilityService.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, name)`. |
| `AgentCapabilityFacade.SetCatalogEnabledAsync` / `SetEntryEnabledAsync` | Persist toggles in `capabilities.json` without rediscovery or client disposal. MCP entries require `Mcp.Manage` and skills require `AI.Manage`. |
| `McpFacade.GetManagementInfoAsync()` | Read MCP state with `Mcp.View`. Connection details require `Mcp.Manage`. |
| `AgentCapabilityFacade.GetManagementInfoAsync()` | Read the combined catalog with `AI.View`. MCP entries also require `Mcp.View`. An unreadable core store or source fails the read. |
| `AgentCapabilityFacade.RefreshAsync()` | With `AI.Manage`, invalidate capability source caches and rebuild management without changing enablement or its revision. |
| `McpFacade.ReloadExternalProfilesAsync()` | With `Mcp.Manage`, reload external profiles without reading unrelated sources or writing enablement. |

Hosts cache discovered clients and row errors. They do not watch files or cache failed store loads. After manual repair, refresh or reload each host. An unreadable store on first discovery fails MCP-enabled turns. Disabling the MCP catalog isolates chat, while combined management still needs a readable store.

Read management separately after a successful command. If that read fails, retry the read. The committed write still stands.

## Troubleshooting

- **Hosted server missing:** check type discovery, author enablement, required modules, `TransportKind`, saved MCP exposure/restart state, and `MapMonica()`.
- **Remote tools missing:** check profile discovery errors and access gates in `/ai/capabilities/mcp` (`McpFacade.GetManagementInfoAsync()`), then run `TestConnectivityAsync`. Use Refresh in the workbench (or explicit facade reload) after disk repair or when cached discovery is stale.
