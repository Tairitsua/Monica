# MCP hosting and external tools

Grant `Mcp.View` for catalog reads and `Mcp.Manage` for connection details, profile changes, probes and skill-pack export. Read-only projections omit external headers and endpoint details. HTTP clients need [endpoint access](../../monica-infra-web/references/access-control.md) through `Mcp.Invoke`.

`AddMcp()` discovers `McpServer<TSelf>` classes in the host's type-discovery scope and manages external HTTP clients. Reference `Monica.AI.Mcp`. It loads `Monica.AI.Skills` and XML documentation independently of chat and providers. To publish business operations, facade methods and class skills together, follow [tool publication](tool-publication.md). For class and file skills, see [runtime skills](runtime-skills.md).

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
- Class skills have no implicit server. Use `AddMcp().Publish("project", tools => tools.IncludeSkills())` to group skills. The host selects the endpoint at startup. Runtime switches narrow the published tools. Check `McpCapabilityEntry.HostExposureActive` for transport exposure.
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

- Use `monica.AddMcp(options => options.EnableProfileEditing = true)` and [a typed editor](../../monica-infra-configuration/references/typed-editing.md) to manage `OptionsMcpClients` at `AI:McpClients` (`Monica.AI.McpClients`). Code-defined clients and local servers reserve their names. Without editing, registrations remain available.
- `McpFacade.TestConnectivityAsync(name)` and `TestExternalProfileAsync(profile)` probe HTTP servers and list tools. Stdio and local HTTP without an absolute display URL report in-process readiness only. Unexposed local entries fail.
- With `Mcp.Manage`, await `McpFacade.ExportSkillPackAsync(serverName, endpointUrl, targetRoot)` and check the result. Only local HTTP servers and host publications can be exported. The generated `references/tools.json` contains the published contracts. Treat the pack as a snapshot and use `tools/list` for current availability. The target skill directory must not exist.

### Profile storage and recovery

- Enter HTTP(S) endpoints without embedded credentials. Use headers for authentication. Each client needs a unique name, description, supported transport and positive connection timeout.
- The server protects each complete header set with Data Protection bound to the client name and endpoint. Share a durable key ring and application name across replicas. Neither management reads nor clipboard copies include header values. Empty input retains them, new headers replace the set, and `ClearStoredHeaders` removes it. Replace or remove headers before switching endpoints. If the host loses access to a key, restore it or replace the credentials.
- With `Mcp.Manage`, pass the management snapshot's `ProfileRevision` to saves and deletes. Switches use `CapabilityRevision`. The shared editor requires `Configuration.View` and `Configuration.Edit`. Reload stale forms before resubmission. Enter existing file-based connections through the profile page when upgrading.

### Commands, queries and explicit reload

| API | Result and behavior |
| --- | --- |
| `McpFacade.SaveExternalProfileAsync(profile, profileRevision)` | Commit and return credential-free metadata. Switches remain unchanged. A success message calls for checking propagation or history. |
| `McpFacade.DeleteExternalProfileAsync(name, profileRevision)` | Delete the profile, invalidate clients and remove its override. If a successful result carries a warning, check the active catalog and history. Retry `IAgentCapabilityService.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, name)` only if an override remains. |
| `AgentCapabilityFacade.SetCatalogEnabledAsync` / `SetEntryEnabledAsync` | Persist [managed switches](runtime-skills.md) without rediscovery or client disposal. MCP entries require `Mcp.Manage` and skills require `AI.Manage`. |
| `McpFacade.GetToolManifestAsync(name)` | Inspect host selection and excluded candidates with `Mcp.Manage`. This report is independent of the caller-specific list. |
| `McpFacade.GetManagementInfoAsync()` | Read MCP state with `Mcp.View`. Connection details require `Mcp.Manage`. |
| `AgentCapabilityFacade.GetManagementInfoAsync()` | Read the combined catalog with `AI.View`. MCP entries also require `Mcp.View`. An unreadable core store or source fails the read. |
| `AgentCapabilityFacade.RefreshAsync()` | With `AI.Manage`, invalidate capability source caches and rebuild management without changing enablement or its revision. |
| `McpFacade.ReloadExternalProfilesAsync()` | With `Mcp.Manage`, reload external profiles without reading unrelated sources or writing enablement. |

Read the typed entries in the returned snapshot directly. After checking the catalog result, use `snapshot.McpEntries.OfType<McpCapabilityEntry>()` from `Monica.AI.Mcp.Models`. `Origin` distinguishes local servers, host publications and external clients. Each tool provides `Parameters` for inspection and `ParametersSchemaJson` for the full input contract. Use `HostExposureActive` for the local transport and `IsEnabled` for assistant access. A published endpoint can serve other clients while assistant access is off. Inside Monica chat, local and external MCP tools require an individual decision and are omitted from Read Only. [Conversation grants](tool-publication.md#control-chat-tool-access) apply only to native functions. MCP clients and servers retain their own authorization.

Hosts cache discovery until the managed connections change or an operator requests rediscovery. An unreadable store on first discovery fails MCP-enabled turns. Disabling the MCP catalog isolates chat, while combined management still needs a readable store.

Read management separately after a successful command. If that read fails, retry the read. The committed write still stands.

## Troubleshooting

- **Hosted server missing:** check type discovery, author enablement, required modules, `TransportKind`, host publication selection, and `MapMonica()`.
- **Remote tools missing:** check profile discovery errors and access gates in `/ai/mcp` (`McpFacade.GetManagementInfoAsync()`), then run `TestConnectivityAsync`. Use Refresh in the workbench (or explicit facade reload) to retry discovery after connection errors.
