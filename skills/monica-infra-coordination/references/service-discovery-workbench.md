# Service discovery workbench

Grant `ServiceDiscovery.View` for the scoped registry and endpoint discovery facades, their pages and registry reads. This read is sensitive because the evidence includes instance metadata and target addresses. Refreshing the declared target inventory uses the same permission. Only `ServiceDiscovery.Manage` authorizes releasing leadership or forcibly deleting a leader record. Membership and client resolution continue to use the host runtime.

Hosts reference `Monica.ServiceDiscovery.UI` for either workbench. Headless membership and endpoint clients reference `Monica.ServiceDiscovery`.

`monica.AddServiceDiscoveryUI()` adds the full Service Discovery workspace (bringing Service Discovery, Localization, and Shell UI); `monica.AddServiceEndpointDiscoveryUI()` adds only `/service-discovery-manage/endpoints` without requiring a membership store. Configure the underlying role, storage, or endpoints in [service discovery](service-discovery.md), and enforce host access via `$monica-infra-ui` (`references/shell-and-access.md`).

## Workspaces and routes

| Route | Purpose |
| --- | --- |
| `/service-discovery-manage` | Registry roster, heartbeat horizon, and `?view=atlas` Deployment & roles view. |
| `/service-discovery-manage/dependencies` | Compiled cross-domain dependency graph and coupling matrix (`Real remote` filter). |
| `/service-discovery-manage/subdomains` | Subdomain directory, single-host vs shared coverage, and external callers. |
| `/service-discovery-manage/current-host` | Local host identity, registration, election status, and provider lease side-by-side. |
| `/service-discovery-manage/endpoints` | Outbound endpoint resolution diagnostics and bounded HTTP header-stage samples. |

## Reading workbench evidence accurately

- **Frozen inspectors:** opening a service (`?inspect=<appId>`) freezes a detached snapshot; periodic page refreshes do not overwrite the open inspector.
- **Presence vs health:** `Running` reflects unexpired store registration entries, not HTTP readiness; `Offline` marks predefined services with no active registration.
- **Leader lag & resignation:** a registration's `IsLeader` badge is heartbeat-reported and can lag the authoritative `service-discovery:<AppId>` lease shown on Current Host. Local resignation stops renewal; force-delete removes only the leader key.
- **Endpoint samples:** HTTP observations end at response headers (2xx does not confirm payload decoding or business completion) and strip credentials, paths, queries, and bodies.
- **Options:** set `ModuleServiceDiscoveryUIOption.DisplayMetadataKeys` to surface custom environment metadata (such as `K8S_LISTENING_ADDRESSES`), and `DisableListeningAddressDisplay` to hide bound address links.
