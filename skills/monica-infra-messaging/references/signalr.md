# SignalR

Reference `Monica.SignalR` for hubs and operators. Add `Monica.SignalR.UI` to the host for the optional debug workbench.

Detailed hub errors follow the Core-owned [application debug policy](../../monica-infra-hosting/references/debug-mode.md), defaulting to false. The previous unconditional enablement is removed. Global and mapped-hub native options must agree with that frozen policy; conflicts fail options validation. Test-token issuance, send metrics, and target-identifier capture remain independent.

Use SignalR when the application sends typed methods to currently connected Web clients. Registration, hub mapping, and the host endpoint lifecycle are all required; the module alone does not create a callable hub.

`monica.AddSignalR()` needs a web host and must be completed with `AddSignalR<TIHubOperator,THubOperator,TContract,TUser>()`, which registers SignalR services and satisfies the module's required feature. Map each hub with `MapSignalRHub<THub>("/path")`. `TContract` implements `ISignalRHubContract`, `TUser` implements `ICurrentUser`, and the operator implements `ISignalRHubOperator<TContract,TUser>`. Inject the operator to select users or connections and invoke typed client methods. When the Authentication module is present, mapped hub paths are added to its browser WebSocket query-token allowlist. `SignalRFacade` supplies hub, connection, and send diagnostics; pending send counters report Monica-observed tasks, not private SignalR transport queue depth.

Given application types `IUpdatesClient : ISignalRHubContract`, `UpdatesHub : SignalRHub<IUpdatesClient>`, and `UpdatesHubOperator : CurrentUserSignalRHubOperator<IUpdatesClient, UpdatesHub>`, register and map the typed hub inside the host's existing `builder.AddMonica(...)` callback:

```csharp
monica.AddSignalR()
    .AddSignalR<
        ISignalRHubOperator<IUpdatesClient, ICurrentUser>,
        UpdatesHubOperator,
        IUpdatesClient,
        ICurrentUser>()
    .MapSignalRHub<UpdatesHub>("/hubs/updates");
```

Pass the host's `ISignalRConnectionRegistry` and `ILogger<UpdatesHub>` to `SignalRHub<IUpdatesClient>`. The protected read-only `Logger` shares the connection log category with hub methods. After `builder.Build()`, the Web host calls `app.UseMonica()` then `app.MapMonica()` before starting; Monica maps the registered hub during that endpoint lifecycle. See [host composition](../../monica-infra-hosting/references/host-composition.md). Resolve `ISignalRHubOperator<IUpdatesClient, ICurrentUser>` through DI, then use its `Clients`, `User(...)`, `Users(...)`, or `Groups` surface to target a current connection. User targeting requires a stable `ICurrentUser.Id`; a user who disconnects is no longer a delivery target.

## Swagger descriptions

Register `AddSwagger()` and chain `AddSignalRSwagger(options => options.ScanAssembly(typeof(UpdatesHub).Assembly))` on the SignalR registration. `SignalRSwaggerOptions` (in `Monica.SignalR.Models`) controls assembly scanning and candidate documents. The first-party OpenAPI document transformer adds synthetic POST paths, not mapped HTTP endpoints. These operations carry `x-monica-documentation-only: true` and `x-monica-transport: "signalr"`; the OpenAPI workbench shows their schemas without HTTP execution controls.

Use Monica-owned attributes from `Monica.SignalR.Annotations`: `[SignalRHub("/hubs/updates", autoDiscoverMethods: true)]` opts into discovery of eligible public methods. By default, `autoDiscoverMethods` is false and only `[SignalRMethod]` methods are included. Methods document all their client parameters as a named JSON wrapper (the actual SignalR protocol passes positional arguments). Use `[SignalRHidden]` to exclude a method or parameter; cancellation tokens and framework lifecycle callbacks are always excluded. `hubMethodsScan: SignalRHubMethodsScan.IncludeInherited` also documents inherited business methods; the default is declared methods only.

With `AddApplicationModel()`, concrete `Hub` subclasses follow the [native Swagger document rules](../../monica-infra-web/references/api-documentation-and-visibility.md). Their assembly owns inherited methods. A disabled role's scanned hub contributes no paths, tags, or schemas. Manual execution policy does not disable selected role endpoints.

Recognized tags become native `ApiDescription.GroupName` overrides, and `DocumentNameResolver` retains priority. A `[SignalRHub(documentNames: ...)]` selector overrides default ownership routing through an explicit group for each selected document; the final host inclusion predicate can still exclude methods. A null selector uses the global candidate selection and native ownership, while an explicit empty array selects all documents even if the global selection is restricted. Neither permits a disabled hub. `DisplayInDocument` or `DisplayInDocuments` sets the global candidate selection and intersects native routing. Host-owned documents registered through `ExtendOpenApiAction` with `AddDocument(...)` keep their custom predicate behavior. These rules are independent of registration order.

Standalone hosts and annotated interfaces or non-hub classes use candidate selection without concrete-hub role routing. Each included method must generate a distinct POST path in its document; a conflicting POST fails generation with its source information, while a different HTTP verb at the same path can coexist.

## Browser debug workbench

`SignalR.View` admits the three diagnostic pages and the hub, connected-user and send snapshots. Grant `SignalR.Send` for browser invocation, quick send and diagnostic callbacks. Issuing a test JWT additionally requires `SignalR.IssueTestToken` and the configured token capability. These workbench permissions do not change the consumer hub’s connection or method authorization.

Add `monica.AddSignalRUI()` alongside the typed registration and hub mapping. The UI requires the SignalR module, authorization, localization and the Console document. All three pages work without Shell. Register `AddUIShell()` for shared navigation. `ModuleSignalRUIOption.DefaultAccessToken` defaults to null. `EnableTestUserConnection` also defaults to null, allowing test-user token generation only in Development and when an `IAccessTokenIssuer` is available. An explicit true or false overrides the environment check, but the issuer is still required. Generated tokens are valid JWTs for random users; enable this capability only on trusted debugging hosts.

The Console loads `signalr-debug.js` on entry to the workbench. The first connection loads `_content/Monica.SignalR.UI/UISignalR/signalr.min.js` if the client is absent. Inspecting the catalog or server-side evidence alone does not download this additional client. If Connect fails, check both the client asset and the mapped hub negotiation endpoint.

The SignalR family has three sibling routes: `/signalr-debug` for the browser workbench, `/signalr-debug/sends` for observed server-send evidence, and `/signalr-debug/connections` for the tracked host registry. All three routes render the same owning component and retain its single browser connection, argument drafts, listener state and trace while navigating within the family. Leaving the family retires that state; it is not a circuit-global connection. The contextual rail and shell navigation use normal route links. The masthead copies the full host name and reports the clipboard result. The trace, connection registry and send-target sheet keep independent page selections in `tracePage`, `page` and `targetPage`. Changing the registry page size resets its page.

The browser workbench keeps the contract desk beside the newest-first trace. Its Invoke, Callbacks and Quick send tools do not replace the trace. Changing the draft hub while connected never retargets the WebSocket: the contract catalog stays pinned to `ConnectedHubRoute` until disconnect or reconnect. Route-specific listener reconciliation and connection generations reject callbacks from a replaced session. Callback identity uses the method name, independently of mutable display text.

The Invoke form preserves matching parameter names when you switch methods on the same hub. Late edits, Clear and Invoke from the previous form cannot change or call the new target. Invoke captures the submitted arguments before checking `SignalR.Send`. Changing the method, refreshing the catalog or replacing the connection during that check cancels the pending call. Review the current target and invoke again.

Invocation validation and execution share `SignalRInvocationArgumentParser`. Empty fields retain its CLR defaults; they are not required-field errors. Hub metadata reflects public instance methods declared on each mapped hub, with parameter type names; it does not establish client/server direction or discover the complete typed client contract. The Server sends marker identifies methods actually present in observed send metrics, rather than claiming direction metadata. The quick sender invokes `ReceiveTestMessage(string user, string message)` on a hub exposing those two string arguments. Enter submits a message and Shift+Enter inserts a line. Holding Enter or confirming input method composition does not repeat or submit a send.

The callback probe sends a real server-to-client callback to this browser's current connection, using the first enabled listener and parser-default arguments. `SignalRFacade.SendDebugCallbackAsync` requires a mapped route and a declared method with the matching argument count; it does not invoke that hub method or broadcast to other connections. No HTTP endpoint is added. The caller owns connection selection and payload values. Enabled send metrics observe the probe under a Client selector, while the browser trace independently establishes receipt. Successful server task completion alone is not receipt evidence.

All filters, sorting, pagination and evidence selections use query parameters. The workbench holds `tool`, `hub`, `method`, `catalogQ`, `callbackQ`, `enabled`, `traceType`, `traceQ`, `tracePage` and `event`; send evidence holds `hub`, `focus`, `q`, `scale`, `all`, `method` and `targetPage`; the connection registry holds `filter`, `q`, `sort`, `dir`, `page`, `size` and `conn`. Evidence openings push history; ordinary filter edits replace it. Escape, backdrop and Close dismiss the native right-side sheet and clear its selection without discarding filters. A connection sheet detaches its identity, claims and successful capture time on opening; subsequent captures or disconnects do not mutate that copy. Unknown or evicted selections show explicit unavailable evidence.

Page retirement closes operation admission, unsubscribes state notifications, retires the JavaScript session, and drains admitted operations and queued renders. Initialization, invocation, and disposal share the existing session gate, including imports that finish after retirement begins. JavaScript first stops callback producers, then drains tracked callbacks before acknowledging shutdown. The .NET callback reference is released only after a confirmed drain or circuit disconnection. A bounded wait for that acknowledgement can finish earlier while a continuation retains callback ownership; the bound does not apply to an unfinished import or invocation waiting ahead of disposal at the gate.

## Read diagnostic evidence

Hub metadata, tracked connections, and server sends are independent captures. Their initial load and manual refresh expose the following states; connected-user captures also refresh after stable browser connection transitions.

| Capture state | Meaning |
| --- | --- |
| Not loaded | No successful capture exists; an empty list alone is not evidence. |
| Loading | A capture is in progress; the previous successful evidence can remain visible. |
| Successful and empty | The source returned an empty capture successfully. |
| Failed | The latest attempt failed; the last successful evidence and its UTC capture time remain available. |
| Send diagnostics disabled | A successful snapshot reports `IsEnabled == false`; this is distinct from failure or no capture. |

Hub and connection state record UTC timestamps of the last success. Server sends use `SignalRSendDiagnosticsSnapshot.SnapshotTimeUtc`. These times describe captures, not continuous monitoring. The Connected Users list contains connection records from the default process-local registry, not distinct users or every connection in a deployment. `SignalRHub<TContract>` registers authenticated connections; mapped hubs using other base classes, anonymous connections, and connections on other hosts can be absent. The browser's absence from the latest successful registry capture means only that it was not observed there. It does not establish its authentication status, and failed or loading captures cannot support that warning.

`ModuleSignalROption.EnableSendMetrics` is off by default. Enabling it measures server-to-client send tasks observed through Monica's operator wrappers. Pending counts describe those in-flight tasks; completed and failed counts describe their outcomes since process start. A completed server send is not proof that this browser received or processed a callback. The browser trace and listener counts provide separate evidence for enabled listeners in this page's session; the trace retains at most 1,000 entries. Each event has a stable session identity, a UTC timestamp and retained full payload or available error-stack details. Clearing it also resets the browser receipt total. Displayed timestamps use the shell-owned deployment clock.

Send summaries group by hub and client method. A method needs attention when it has pending tasks, failed tasks, or an observed completed/failed duration whose maximum is at least 1,000 ms. This is a fixed UI threshold, not a transport timeout or SLA. Standing prioritizes Failed, In flight, Peak ≥ 1 s, then Fast & clear. Duration lanes offer log/linear scales, an average-to-maximum span and a last-duration diamond; in-flight-only methods with no finished samples remain hatched and unobserved. No percentiles, spike timestamp or acknowledgement is inferred.

`SignalRSendDiagnosticsSnapshot.IncludesTargetIdentifiers` reports the capture policy even for an empty or all-clients-only capture. Count-only target cards identify redaction explicitly. User targets use captured display names when available and otherwise retain the raw ID with an offline fallback label; links search the full connection identity and claims. Connection tenure groups sessions by stable user ID, then user name, and finally individual connection ID; a browser match and users with multiple sessions appear first. The display names authenticated users and connection rows separately. An optional deployment-wide/anonymous total is not supplied by this host registry.

`TargetMetricCount` counts diagnostic rows, and `TargetCount` counts supplied target or exclusion identifiers, not online recipients; an `All` target has zero explicit identifiers. `IncludeSendDiagnosticTargetIdentifiers` defaults to false and should be enabled only where connection, group, and user identifiers may be retained. Retained display names are resolved from the connection registry when target details are captured and may be empty. These captures do not expose SignalR's private transport queue or recipient acknowledgements.

If a browser cannot connect, check the mapped route and host endpoint lifecycle first, then authentication: when Monica's Authentication module is present, mapped hub routes are added to its WebSocket query-token allowlist. Use `SignalRFacade` for mapped hubs, tracked connections, and observed sends; keep the scope of each capture visible when interpreting it.

## Source and behavioral checks

`src/Messaging/Monica.SignalR/Modules/ModuleSignalR.cs` owns the required feature, typed registration, and hub mapping; `src/Messaging/Monica.SignalR/Abstractions/SignalRHub.cs` and `SignalRHubOperator.cs` define the example's base types. `tests/Test.Monica.Messaging/SignalR/Modules/ModuleSignalRJsonProtocolTests.cs` composes the four-type registration with the operator interface as `TIHubOperator`.

`Services/Support/SignalRSwaggerDocumentTransformer.cs` applies concrete-hub document routing before generating operations and schemas. `tests/Test.Monica.Messaging/SignalR/Modules/SignalRSwaggerDocumentTests.cs` uses `ISwaggerDocumentProvider` to cover role and schema isolation, inherited business methods, explicit selectors and groups, final host predicates, standalone/interface contracts, visible parameters, and path collisions.

`src/Messaging/Monica.SignalR.UI/Modules/ModuleSignalRUI.cs`, `UISignalR/State/SignalRDebugPageStateFactory.cs`, `UISignalR/State/SignalRDebugPageState.cs`, `UISignalR/Support/SignalRDebugJsClient.cs`, and `wwwroot/UISignalR/signalr-debug.js` own workbench registration, captures, route catalogs, generations, and session retirement. `tests/Test.Monica.UI/SignalR/UISignalR/Support/SignalRDebugSessionTests.cs` protects route separation, argument snapshots, method and connection changes during authorization, listener reconciliation, stale generations, retained captures, registry absence and late imports. `tests/Test.Monica.UI/SignalR/signalr-debug-session.test.mjs` protects browser callback production and shutdown drainage. Send task and target scope are defined by `src/Messaging/Monica.SignalR/Models/SignalRSendDiagnosticsSnapshot.cs` and `src/Messaging/Monica.SignalR/Metrics/`.

`tests/Test.Monica.Messaging/SignalR/Facades/SignalRDebugCallbackTests.cs` verifies mapped-method selection, single-connection delivery, redacted identifiers and failed-send observations through a composed host. `tests/Test.Monica.UI/SignalR/UISignalR/Support/SignalRDiagnosticRulesTests.cs` checks the 1,000 ms boundary, in-flight-only evidence, standing priority, user grouping, full claim search and detached claims. Native keyboard lanes and frozen-sheet history are checked in the running UI, without adding rendering tests for visual composition.
