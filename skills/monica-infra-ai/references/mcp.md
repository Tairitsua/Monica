# MCP hosting and external tools

Grant `Mcp.View` to inspect the catalog and `Mcp.Manage` to inspect or change external profiles, run probes or export skill packs. Read-only projections omit external headers and endpoint details. Grant `Mcp.Invoke` separately to HTTP clients. Configure these rules with `monica.AddAuthorization(...)`.

The MCP HTTP transport is a Monica operational endpoint. Its route group requires `Mcp.Invoke` even if another policy admits the workbench. If startup reports a missing contract on an extension route, declare its permission at mapping time. See [endpoint access](../../monica-infra-web/references/access-control.md).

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
    monica.AddMcp();
    monica.AddAuthorization(a => a.For(McpPermissions.Invoke).RequirePolicy("McpClients"));
});
```

- **Hosting:** independent servers default on; client-only hosts have no local transports. Web hosts map `/mcp/{serverName}` (`ConfigureMcpHttpEndpoint(...)`). Multi-server HTTP requires default stateless mode (SDK 1.2.0 stateful sessions are not partitioned by server name).
- Exposed HTTP requires `Mcp.Invoke`. Missing rules deny access. Configure a host authentication scheme for authenticated clients. For a deliberately public server, scope `AllowAnonymous()` to this permission. See $monica-infra-web (`references/access-control.md`).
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

- **Runtime profiles & headers:** User-defined profiles are stored in `ModuleMcpOption.ExternalMcpClientProfileStoreFilePath` (default `monica_data/ai/external_mcp_clients.json`, independent of `ModuleAIOption.StorageRootPath`). External profile headers are stored as connection config (not write-only like provider API keys); protect the profile file, its directory and temporary files, and treat Copy MCP configuration output as credential-bearing.
- **Connectivity checks:** `McpFacade.TestConnectivityAsync(name)` and `TestExternalProfileAsync(profile)` probe HTTP servers and list tools (stdio and local HTTP without an absolute display URL report in-process readiness only). Unexposed local entries report failure.
- **Skill-pack export:** `McpFacade.ExportSkillPack(serverName, endpointUrl, targetRoot)` exports a local/skill-backed HTTP server to a target directory on the host filesystem without overwriting existing directories (external clients and stdio servers cannot be exported).

### Profile storage and recovery

- The file uses PascalCase v1 JSON (an object with integer `Version: 1` and a `Profiles` array), not the general AI store's web JSON schema. Only a missing file or missing parent directory means an empty store.
- Empty/blank or invalid JSON, wrong structure or field types, missing/blank or duplicate trimmed case-insensitive names, invalid header objects/keys/values, undefined enum values and a persisted `Origin: Code` fail with `InvalidDataException` identifying the file and invalid location. Defined enum names and integer values are accepted. Permission and other I/O failures propagate. Save and delete first validate the existing file; they never repair or overwrite a corrupt document.
- A structurally valid row with an invalid connection (such as a malformed endpoint, blank description or timeout below one second) is retained unchanged with a row-level `DiscoveryError` and no tools. Edit or delete that row to recover it. Submitted profiles require valid HTTP(S) endpoints, nonempty names/descriptions, defined transport modes, timeouts of at least one second, valid headers and user origin. Saving normalizes only the submitted row; saving or deleting does not change untouched sibling JSON values. Names reserved by local servers (including unexposed definitions) or code-defined external clients cannot be overwritten. A persisted collision fails cold discovery rather than shadowing another MCP entry.
- Profile and general AI file providers share atomic same-directory replacement, with flushed JSON writes and a persistent sibling `.lock` file coordinating read-modify-write across processes. Pure reads open the last published document without acquiring the writer lock. Keep each store on a filesystem that supports this coordination; do not delete its lock file to force a write. Each host owns its own discovery cache.

### Commands, queries and explicit reload

| API | Result and behavior |
| --- | --- |
| `McpFacade.SaveExternalProfileAsync(profile)` | `Task<Result<ExternalMcpClientProfile>>`: commits and returns the normalized profile, invalidates cached external clients, does not read management or write `capabilities.json`. |
| `McpFacade.DeleteExternalProfileAsync(name)` | `Task<Result>`: commits deletion, invalidates cached clients and removes the separate capability override. An Ok result with a message means deletion committed but override cleanup did not complete; retry cleanup via `IAgentCapabilityService.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, name)`, not deletion. |
| `AgentCapabilityFacade.SetCatalogEnabledAsync` / `SetEntryEnabledAsync` / `SetSkillMcpServerEnabledAsync` | `Task<Result>`: persist only enablement state in `capabilities.json`; do not rediscover or dispose MCP clients. Skill MCP exposure still requires a host restart. |
| `AgentCapabilityFacade.GetManagementInfoAsync()` | `Task<Result<AgentCapabilityManagementInfo>>`: reads current gates using cached source discovery; fails as a whole when a core store/source is unreadable. |
| `AgentCapabilityFacade.RefreshAsync()` | `Task<Result<AgentCapabilityManagementInfo>>`: invalidates all capability source caches and rebuilds management without writing `capabilities.json` or incrementing its revision. |
| `McpFacade.ReloadExternalProfilesAsync()` | `Task<Result>`: invalidates and rediscovers external profiles only, without reading unrelated capability sources or writing enablement. |

Queries and agent turns reuse the host's warm external client cache, including cached row-level discovery errors. There is no background file monitoring. Failed cold store loads are not cached. To pick up manual file edits, back up and repair or restore invalid storage, then use explicit refresh/reload on each running host; no host restart is required. A cold unreadable external store fails MCP-enabled chat turns; disabling the MCP catalog isolates chat from external discovery but does not make unified management succeed.

After any successful command, read management separately if a snapshot is needed. A failed readback does not undo a committed write. The operator UI retains its prior snapshot with a stale notice and Retry action and clears affected probe evidence; it does not ask users to resubmit committed changes.

## Troubleshooting

- **Hosted server missing:** check type discovery, author enablement, required modules, `TransportKind`, saved MCP exposure/restart state, and `MapMonica()`.
- **Remote tools missing:** check profile discovery errors and access gates in `/ai/capabilities/mcp` (`AgentCapabilityFacade.GetManagementInfoAsync()`), then run `TestConnectivityAsync`. Use Refresh in the workbench (or explicit facade reload) after disk repair or when cached discovery is stale.
