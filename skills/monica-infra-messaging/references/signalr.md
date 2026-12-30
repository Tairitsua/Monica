# SignalR

Use `Monica.SignalR` to invoke typed client methods on connected web clients. For durable delivery, see the [event bus](event-bus.md). A disconnected user is no longer a hub target.

In a web host, complete `monica.AddSignalR()` with the required four-type registration and map each hub. The example assumes `IUpdatesClient : ISignalRHubContract`, `UpdatesHub : SignalRHub<IUpdatesClient>` and `UpdatesHubOperator : CurrentUserSignalRHubOperator<IUpdatesClient, UpdatesHub>`.

```csharp
monica.AddSignalR()
    .AddSignalR<
        ISignalRHubOperator<IUpdatesClient, ICurrentUser>,
        UpdatesHubOperator,
        IUpdatesClient,
        ICurrentUser>()
    .MapSignalRHub<UpdatesHub>("/hubs/updates");
```

Pass `ISignalRConnectionRegistry` and `ILogger<UpdatesHub>` to the hub base constructor. After build run `app.UseMonica()` then `app.MapMonica()` as part of [host composition](../../monica-infra-hosting/references/host-composition.md). With Authentication, mapped hub routes enter the WebSocket query-token allowlist.

Resolve `ISignalRHubOperator<IUpdatesClient, ICurrentUser>` through DI. Use `Groups` to manage memberships. A custom operator implements `ISignalRHubOperator<TContract,TUser>` with `TUser : ICurrentUser`.

## Choose the delivery scope

For a known audience, let one replica handle the event. Target `hub.Clients.User(userId)`, `Users(ids)`, `Group(name)` or `All` directly. User IDs must match the configured SignalR user identifier. Configure a shared SignalR backplane for cross-instance delivery. Checking local presence first drops recipients connected elsewhere.

When permissions, filters or reply versions depend on the connection, use [per-instance delivery](event-bus.md) on the distributed handler. Keep shared business effects in a separate competing handler. Before accepting clients, wait for `IsTransportReady` on the instance subscriptions required from the moment of connection. Decide which other streams can tolerate a missed update.

```csharp
[ReceiveOnEachInstance]
public sealed class EventHandlerUpdate(IUpdatesOperator hub)
    : IEventHandler<Update>
{
    public async Task HandleEventAsync(Update update, CancellationToken cancellationToken)
    {
        foreach (var connection in hub.Local.Connections)
        {
            if (connection.GetState<Watch>() is { } watch && watch.Key == update.Key)
                await connection.Client.ReceiveUpdate(update, watch.Version);
        }
    }
}
```

`Local` reads authenticated connections tracked by this hub on this process. Each tab has its own `User` and saved state. `connection.Client` sends only to that tab. Sending to the user ID inside this loop would also reach other sessions and could duplicate or disclose filtered content. `Local.GetUsers()`, `GetUser(username)` and `IsUserOnline(userId)` are local presence queries even with a backplane.

With `Monica.Generators`, `MO3001` warns when a distributed single or batch handler directly uses `Local` without `[ReceiveOnEachInstance]`. The analyzer checks the handler declaration, including inherited attributes. Review indirect calls through services separately.

Detailed errors follow the [application debug policy](../../monica-infra-hosting/references/debug-mode.md), off by default. Conflicting global or mapped-hub options fail validation. Debug mode is independent of test tokens, send metrics and identifier capture.

## Swagger descriptions

Register `AddSwagger()` and chain `AddSignalRSwagger(options => options.ScanAssembly(typeof(UpdatesHub).Assembly))` on the SignalR registration. `SignalRSwaggerOptions` (in `Monica.SignalR.Models`) controls assembly scanning and candidate documents. The first-party OpenAPI document transformer adds synthetic POST paths, not mapped HTTP endpoints. These operations carry `x-monica-documentation-only: true` and `x-monica-transport: "signalr"`; the OpenAPI workbench shows their schemas without HTTP execution controls.

Use Monica-owned attributes from `Monica.SignalR.Annotations`: `[SignalRHub("/hubs/updates", autoDiscoverMethods: true)]` opts into discovery of eligible public methods. By default, `autoDiscoverMethods` is false and only `[SignalRMethod]` methods are included. Methods document all their client parameters as a named JSON wrapper (the actual SignalR protocol passes positional arguments). Use `[SignalRHidden]` to exclude a method or parameter; cancellation tokens and framework lifecycle callbacks are always excluded. `hubMethodsScan: SignalRHubMethodsScan.IncludeInherited` also documents inherited business methods; the default is declared methods only.

With `AddApplicationModel()`, concrete `Hub` subclasses follow the [native Swagger document rules](../../monica-infra-web/references/api-documentation-and-visibility.md). Their assembly owns inherited methods. A disabled role's scanned hub contributes no paths, tags, or schemas. Manual execution policy does not disable selected role endpoints.

Recognized tags become native `ApiDescription.GroupName` overrides, and `DocumentNameResolver` retains priority. A `[SignalRHub(documentNames: ...)]` selector overrides default ownership routing through an explicit group for each selected document; the final host inclusion predicate can still exclude methods. A null selector uses the global candidate selection and native ownership, while an explicit empty array selects all documents even if the global selection is restricted. Neither permits a disabled hub. `DisplayInDocument` or `DisplayInDocuments` sets the global candidate selection and intersects native routing. Host-owned documents registered through `ExtendOpenApiAction` with `AddDocument(...)` keep their custom predicate behavior. These rules are independent of registration order.

Standalone hosts and annotated interfaces or non-hub classes use candidate selection without concrete-hub role routing. Each included method must generate a distinct POST path in its document; a conflicting POST fails generation with its source information, while a different HTTP verb at the same path can coexist.

## Browser debug workbench

Add `Monica.SignalR.UI` and `monica.AddSignalRUI()` alongside the mapped registration. The workbench requires authorization, localization and Console. Shell navigation is optional. Keep workbench grants separate from hub authorization.

| Grant | Capability |
| --- | --- |
| `SignalR.View` | Inspect hubs, tracked connections and observed sends across all three routes. |
| `SignalR.Send` | Invoke methods, quick send and probe a callback. |
| `SignalR.IssueTestToken` | Issue a real JWT for a random test user when enabled. |

`ModuleSignalRUIOption.DefaultAccessToken` and `EnableTestUserConnection` default to null. Test-user issuance defaults to Development and calls `IAccessTokenIssuer.Issue(claims)` for a random identity with no business grants or refresh session. Register the issuer with `monica.AddAuthentication(...)` from `Monica.Authority`. An explicit switch overrides the environment check. Restrict issuance to trusted debug hosts.

At `/signalr`, connect to the mapped hub. If negotiation fails, check endpoint mapping, client asset loading and authentication. Changing a draft route leaves the existing connection on its original hub. Reconnect to change the target. The three sibling routes retain one browser session until you leave the family.

- The catalog reflects declared public hub methods. It cannot infer the whole typed client contract or method direction. Empty arguments take parser defaults. Quick send needs `ReceiveTestMessage(string user, string message)`.
- A callback probe sends to this browser's current connection using the first enabled listener. `SignalRFacade.SendDebugCallbackAsync` requires a mapped route and declared method with matching argument count. The probe sends a client callback without executing the hub method. Check the browser trace to confirm receipt.

## Read diagnostic evidence

Use `SignalRFacade` for independent hub, connection and send captures. Check the last successful capture time. Failed refreshes may retain old data. Distinguish a successful empty snapshot from a missing capture or disabled metrics.

| Evidence | Scope |
| --- | --- |
| `/signalr/connections` | The default process-local registry tracks authenticated connections registered by `SignalRHub<TContract>`. Other hosts, anonymous connections and other hub bases may be absent. One user can have several connections. |
| `/signalr/sends` | Enable `ModuleSignalROption.EnableSendMetrics` (default false) to count in-flight, completed and failed server sends through Monica operators since process start. Pending counts do not expose SignalR's private queue. |
| Browser trace | Enabled listeners in this session provide receipt evidence for up to 1,000 retained entries. A completed server send alone cannot establish receipt. |

`TargetMetricCount` counts diagnostic rows. `TargetCount` counts supplied or excluded identifiers, so `All` can show zero even with online recipients. `IncludeSendDiagnosticTargetIdentifiers` defaults to false. Enable it only where retaining user, group and connection identifiers is permitted. Check `SignalRSendDiagnosticsSnapshot.IncludesTargetIdentifiers` even when the capture is empty.
