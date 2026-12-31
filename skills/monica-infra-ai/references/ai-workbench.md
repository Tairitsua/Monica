# AI operator workbench

`monica.AddAIUI()` adds full chat and administration pages to the Console document with skill, MCP and localization services. Add `monica.AddUIShell()` only when the host needs shared navigation. Complete a Web host with `app.UseMonica()` and `app.MapMonica()`, and configure at least one provider via [chat and providers](chat-and-providers.md).

For an application-wide launcher, register [Embedded Assistant](assistant.md) separately. `AddAIUI()` alone adds no launcher. See [Continue a conversation](assistant.md#continue-a-conversation) for draft, page and approval behavior.

## Routes and authorization

| Route | Purpose |
| --- | --- |
| `/ai/chat` | Interactive streaming chat, trajectory inspection, attachments, and per-conversation settings. |
| `/ai/models` | Runtime provider & model overrides, model discovery, and explicit connection/inference probes. |
| `/ai/capabilities` | Runtime skills catalog, gate status, and file-root diagnostics. |
| `/ai/mcp` | External connections and project-defined services, connectivity tests and skill-pack export. |
| `/ai/tools` | Assistant tools and [MCP publication manifests](tool-publication.md). |

- Grant `AI.View` for provider and skill metadata. Provider details, changes, probes and skill management require `AI.Manage`. API keys remain write-only. [HTTP provider discovery](chat-and-providers.md#register-providers-and-models) needs separate registration.
- The chat route, streaming operations, attachments and history require `AI.Chat`. The reference picker calls `AgentCapabilityFacade.GetReferenceCandidatesAsync()` and searches enabled entries locally. It only loads catalogs the caller can view. With no catalog permissions chat still works and the picker is empty. Opening evidence from chat also checks the target component's access. Provider and skill records require `AI.View`, and MCP records require `Mcp.View`. The authenticated circuit principal partitions history. Unauthenticated callers share a workspace partition.
- The tool directory requires `AI.View`. Grant `Mcp.View` for MCP entries and `Mcp.Manage` to compare or export manifests. With `AI.Chat`, invocation links open the current conversation.
- The MCP page requires `Mcp.View`. Grant `Mcp.Manage` for connection profiles, probes and skill pack export. [HTTP invocation](mcp.md) has its own permission. The scoped facades recheck caller access for each operation.

For a catalog detail link, append `?inspect=` and the URL-escaped `entry.Key` to the owning page. Use `WorkbenchRoutes.AICapabilities` for skills and `WorkbenchRoutes.AIMcp` for MCP. Each route checks its own permission and resolves selections within its catalog. Add `&tab=tools` to inspect the tool list.

Use `/ai/chat?session={id}` to reopen a conversation within the caller's history partition.

When embedding an editor in a custom interactive root, include the Console dialog outlets described in `$monica-ui-components` → `references/visual-components.md`.

## Bulk selection

Archive selection survives search changes. **Select visible** targets the displayed results. Restore is immediate. Before permanent deletion, review every selected title and archive time, including filtered-out conversations. If a command arrives after a selection change, verify the refreshed targets and retry.

Enable editing separately for [providers](chat-and-providers.md#runtime-provider-configuration-and-probes), [skill and MCP switches](runtime-skills.md) and [external clients](mcp.md#profile-storage-and-recovery). Each editor records the operator and the reviewed revision. Keep the pages read-only by leaving the corresponding options disabled. Review reload warnings before another edit.

Model discovery also preserves selections across filters. Updating the model list saves directly. In a provider draft, import first, review the updated list, then save the provider.

## Operational caveats

The system record inspector compares prompts that the user can already view. When the comparison exceeds the text or work limit, the inspector reports the prompt change without inline detail and still compares the tool schemas.

- Chat replies and progress messages display raw HTML as text. Application routes in Markdown appear as labels. Use registered destinations for local navigation. External HTTP(S) links open in a new tab. Catalog previews and chunk views allow HTML for host-authored Markdown. Register only trusted sources in the catalog.
- `AIConfigurationFacade.TestProviderAsync` lists metadata. Confirm a live `TestModelAsync` inference probe only when its usage charges are acceptable.
- The picker and clipboard share upload limits and validation. Match models in chat or at `/ai/models` with `AI.Chat`. Estimates exclude staged attachments.
- **Tool approval** shows the tool, redacted arguments and optional skill and script names. Use the same [conversation access controls](assistant.md#choose-access-for-a-conversation) on the card and in the detailed review. The execution details record how an approval was obtained. Closing the review leaves the request pending. Use Stop to cancel the whole turn.
- If the history catalog fails to load, reload it explicitly. The UI blocks automatic writes until the read succeeds.
