# Publish tools for agents

Choose a host boundary first. `Monica.Core` owns authoring attributes, `Monica.AI.Skills` builds typed functions and `Monica.AI.Mcp` hosts MCP. A web application can serve tools without adding a chat provider, model, storage directory or UI.

## Publish public operations

Add `Monica.AI.Mcp` to the host of an existing Monica application, such as `dotnet new monica-orders`. Keep the existing application model, type discovery, HTTP authentication and generated operation bindings. Register a named HTTP client pointing at the application API root, including any path base and a trailing slash. Configure its credentials in the application.

```csharp
using Monica.Core.Execution;
using Monica.Modules;

builder.Services.AddHttpClient("orders", client =>
    client.BaseAddress = new Uri("https://orders.example/"));

builder.AddMonica(monica =>
{
    // Keep the existing application registrations in this block.
    monica.AddAuthorization(auth => auth.For(McpPermissions.Invoke).RequireAuthenticated());
    monica.AddMcp().Publish("reports", tools =>
    {
        tools.IncludePublicOperations("orders", op =>
            op.DomainId == "Ordering" && op.Intent == OperationIntent.Query);
        tools.Exclude("Ordering.Query.GetOrders");
    });
});
```

Call `app.UseMonica()` and `app.MapMonica()` in the web host. Connect a Streamable HTTP client to `/mcp/reports`. Initialize, read `tools/list`, then call the listed tool with arguments matching its input schema. Each operation retains its own name and DTO. A single body argument called `request` is passed as an object under that key. The adapter sends only that value as the downstream body.

For a development endpoint, `tools.IncludePublicOperations("orders")` selects supported public Command, Query and Resource operations. Add an exclusion by operation ID or published alias for exceptions. Includes form a union and exclusions win regardless of order. Overlapping selections for the same operation must use the same named client. Resolve alias collisions at composition time.

- The catalog uses the generated application model and active roles. Routes, scalar query parameters, flat query objects with repeated values and JSON bodies use the generated binding. Cancellation flows to the outgoing request.
- The configured client owns authentication. Monica adds no token forwarding or retries. The receiving endpoint applies its normal authorization, validation, execution pipeline and response policy. A JSON error preserves the payload and marks the MCP call as failed.
- The model needs a public HTTP binding on an active role. Local-only and internal RPC methods, forms, file downloads, streaming and HTTP result types are outside automatic publication. Use a class skill to provide a different contract where needed.
- A category or read hint carries no data policy. The application chooses what its agents can receive. Give the client downstream credentials appropriate for the selected operations.

## Call application contracts

For an integrated host with `AddApplicationModel()` and `AddApplicationInvocation()`, select typed contracts with `tools.IncludeApplicationOperations(op => op.DomainId == "Ordering")`. The generated contract supplies parameter and result schemas. The application invoker dispatches under the current caller using the same local or remote routing as application clients. It owns validation, authorization and execution. A failed result marks the tool step failed.

This selector includes eligible non-public contracts. Add `op.PublicHttpBinding is not null` to limit it to publicly routed contracts, or select by intent and exclude individual IDs. Use the HTTP selector for Resource methods without application contracts. Select only one transport per operation per publication. An application controls which arguments and results may reach the model.

## Combine framework tools and class skills

Use the same selector for a dedicated MCP endpoint and direct typed tools in a chat host. Register the corresponding framework modules in that host. Omit `AddAISkillSystem` for MCP-only applications.

```csharp
using Monica.Core.Authorization.Models;
using Monica.Modules;
using Monica.AI.Skills;

static void SelectSupport(ToolSelection tools)
{
    tools.IncludeFrameworkTools(JobSchedulerPermissions.Group);
    tools.IncludeFrameworkTools(p => p.Group == ConfigurationPermissions.Group &&
                                     p.Effect == PermissionEffect.Read);
    tools.Exclude(PermissionTraits.Sensitive);
    tools.Exclude("jobs_cancel_execution");
    tools.IncludeSkills();
}

monica.AddMcp().Publish("support", SelectSupport);
monica.AddAISkillSystem().UseTools(SelectSupport);
```

`UseTools` adds direct functions to chat. Select a class with `IncludeSkill<T>()`. See [skill execution](runtime-skills.md#chat-execution) for script handling. MCP class skills share the endpoint's instructions and expose resources through `resources/list` and `resources/read`. File skills stay in the chat host. [Independent MCP servers](mcp.md) retain their own transport and tool names.

Large catalogs expose `search_tools` and prioritize the domain of the current page. Search activates matching typed functions for subsequent model requests in this turn. The next turn starts with a fresh selection. Search never expands the host publication.

For an existing facade, register its concrete type with DI, put `[SkillSource("jobs")]` on the type and `[SkillTool(Permission = JobSchedulerPermissions.View)]` on each intended method. Use `Monica.Core.Skills.Annotations`. Register the permission in the module and keep the actual authorization check in the method. The annotation describes the existing check for selection and visibility. Only annotated methods participate. Excluding a trait affects declared permissions carrying that trait. It has no effect on unclassified operations.

`Mcp.Invoke` admits the transport. The server filters clearly denied permissions from `tools/list`. A decision that needs a particular resource is deferred to the facade. Each invocation resolves scoped services under the caller identity. Runtime capability switches can disable a published tool, including functions already retained by a client. Changing the host selection requires recomposing the host.

## Control chat tool access

Chat filters disabled capabilities and denied permissions before discovery. The operation or facade authorizes each invocation. [Conversation choices](assistant.md#choose-access-for-a-conversation) never expand publication or caller permissions.

`ModuleAIOption.MaximumChatAccess` defaults to `ChatAccessMode.FullAccess`. Conversations start in `Default`. Set the ceiling to `Default` to disable Full Access and remembered approvals, or to `ReadOnly` to require verified reads throughout. Modes live in `Monica.AI.Chat.Models`.

| Default native policy | Behavior |
| --- | --- |
| Read with no risk traits | `Allow` runs without a prompt. |
| Classified write or execution with no risk traits | `ConfirmUnlessGranted` asks unless the user chose Full Access or remembered this exact tool. |
| Unknown intent, sensitive, destructive or host-control trait | `Confirm` requires an individual decision even in Full Access. |

Customize `ChatToolPolicy` on `AddAISkillSystem`. Import `Monica.AI.Skills.Services` for `ChatToolDecision` and `Monica.Modules` for `ModuleSkillSystemOption`. Use `Deny` to hide a function from chat. Delegate only operations for which varying arguments are acceptable.

```csharp
monica.AddAISkillSystem(options =>
{
    options.ChatToolPolicy = tool => tool.Name switch
    {
        "jobs_run_recurring_now" => ChatToolDecision.Confirm,
        "jobs_cancel_execution" => ChatToolDecision.Deny,
        _ => ModuleSkillSystemOption.DefaultChatToolPolicy(tool)
    };
}).UseTools(SelectSupport);
```

Read Only requires `ReadOnly == true` even when the policy returns `Allow`. MCP hints and unknown effects are insufficient. For a custom `IAIChatAgentContributor`, use `AddReadOnlyTools` only for functions whose effects the host verifies. `AddTools` and dynamic context functions remain outside Read Only and keep their own ordinary approval rules. Give every function in a composed agent a distinct name. See [runtime skills](runtime-skills.md#chat-execution) for scripts.

## Inspect a release

With `Mcp.Manage`, call `McpFacade.GetToolManifestAsync("support", ct)` from a scope. Inspect the Result before using `Data`. Store the returned `ToolManifest` as JSON for the next deployment. Compare two successful snapshots with `previous.CompareTo(current)`. A missing `Before` means a new tool, a missing `After` means removal and two values describe a changed contract, including schema changes. This report describes host selection before caller-specific checks. Use the caller's `tools/list` for live availability.

| Disposition | What to check |
| --- | --- |
| `Published` | Stable ID, alias, method, role or permission, client, route and input/output schemas |
| `NotSelected`, `Excluded`, `ExcludedByTrait` | Include predicates and exclusions |
| `MissingModule`, `Disabled` | Skill prerequisites and implementation settings |
| `NoPublicBinding`, `NoApplicationContract`, `InactiveRole` | Generated exposure and the roles hosted here |
| `UnsupportedInput`, `UnsupportedOutput` | Signature and transport shape |

Use [skill-pack export](mcp.md) to share published contracts with external clients. Keep the management manifest private to the host. Follow `agent.tool.invoke` on the `Monica.Skills` activity source for execution evidence. The invocation log records endpoint, tool ID, caller ID when available, elapsed time, outcome and trace ID without logging arguments or response bodies.
