# AI operator workbench

`monica.AddAIUI()` adds the AI Assistant chat interface and administration pages to the Console document with knowledge-base, skill, MCP and localization services. Add `monica.AddUIShell()` only when the host needs shared navigation. Complete a Web host with `app.UseMonica()` and `app.MapMonica()`, and configure at least one provider via [chat and providers](chat-and-providers.md).

## Routes and authorization

| Route | Purpose |
| --- | --- |
| `/ai-chat` | Interactive streaming chat, trajectory inspection, attachments, and per-conversation settings. |
| `/ai-providers` | Runtime provider & model overrides, model discovery, and explicit connection/inference probes. |
| `/ai/capabilities` | Runtime skills catalog, gate status, and file-root diagnostics. |
| `/ai/capabilities/mcp` | Inbound/outbound MCP servers, external profiles, connectivity tests, and skill-pack export. |

- Grant `AI.View` for providers, skill metadata and `GET /ai/providers`. Connection details, provider changes, probes and capability management require `AI.Manage`. API keys remain write-only.
- The chat route, streaming operations, attachments and history require `AI.Chat`. Opening evidence from chat also checks the target component's access. Provider and skill records require `AI.View`, and MCP records require `Mcp.View`. The authenticated circuit principal partitions history. Unauthenticated callers share a workspace partition.
- The MCP page requires `Mcp.View`. Grant `Mcp.Manage` for connection profiles, probes and skill pack export. [HTTP invocation](mcp.md) has its own permission. The scoped facades recheck caller access for each operation.

When a chat visit opens without a `session` parameter, the browser adds the initial session to that history entry only if the address is still current. Existing session links, a newer selection and browser history moves take precedence. Opening a different conversation adds its own history entry.

The first chat document loads its keyboard and layout modules. Record sheets track their opener in the browser and release that tracking when the workbench leaves the document. Transcript scrolling and citation tracking attach only when a conversation has turns. New turns reuse that session's controller.

## Dialogs and route lifetime

AI editors use the Console's scoped `MoDialogs` and `MoNotifications`. A chat visit needs no separate dialog dispatcher. When hosting the editors in a custom interactive root, include the Console dialog outlets documented in `$monica-ui-components` (`references/visual-components.md`).

Route owners cancel only their pending sessions and wait for registered business cleanup before releasing the visit. An editor with asynchronous work registers one idempotent retirement callback during initialization. Its owner awaits both `Completion` and `Retirement`. Keep the renderer dispatch passed to the [knowledge page state factories](knowledge-and-rag.md) for publishing state changes.

## Bulk selection

Archive selection survives search changes. **Select visible** targets the displayed results. Restore is immediate. Before permanent deletion, review every selected title and archive time, including filtered-out conversations. If a command arrives after a selection change, verify the refreshed targets and retry.

Model discovery also preserves selections across filters. Updating the model list saves directly. In a provider draft, import first, review the updated list, then save the provider.

## Operational caveats

- Chat replies and execution text display raw HTML as text. Catalog previews and chunk views allow HTML for host-authored Markdown. Register only trusted sources in the catalog.
- **Explicit billing checks:** `/ai-providers` uses `AIConfigurationFacade.TestProviderAsync` (metadata listing) by default; `TestModelAsync` (live inference) runs only on explicit user confirmation for Chat models.
- **Chat attachments:** attach a file with the picker or paste an image or file into the composer when the browser exposes it as a clipboard file. Both inputs use the same upload limits and file validation. Image thumbnails appear in the composer and transcript, and open a full preview when selected. Unsent text drafts stay in transient browser-visit state per conversation, whereas uploaded attachments persist independently until discarded.
- **External script approval:** when a file skill requires authorization at runtime, the transcript shows its script and arguments. Approve or reject there, or open the review for source details. Closing the review leaves the request pending. Use Stop to cancel the whole turn.
- **History read barrier:** if the history catalog fails to load, the UI blocks automatic history writes until an explicit reload succeeds rather than overwriting with an empty catalog.
- **Shared viewers:** JSON tool schemas/payloads use `$monica-ui-components` (`references/json.md`), and timestamps follow `$monica-ui-components` (`references/time-display.md`).
