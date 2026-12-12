# AI operator workbench

`monica.AddAIUI()` adds the packaged AI Assistant chat interface and administration pages along with knowledge-base inventory, skill, MCP, localization, and shell dependencies. Complete a Web host with `app.UseMonica()` and `app.MapMonica()`, and configure at least one provider via [chat and providers](chat-and-providers.md).

## Routes and authorization

| Route | Purpose |
| --- | --- |
| AI Assistant (chat page) | Interactive streaming chat, trajectory inspection, attachments, and per-conversation settings. |
| `/ai-providers` | Runtime provider & model overrides, model discovery, and explicit connection/inference probes. |
| `/ai/capabilities` | Runtime skills catalog, gate status, and file-root diagnostics. |
| `/ai/capabilities/mcp` | Inbound/outbound MCP servers, external profiles, connectivity tests, and skill-pack export. |

- **Authorization boundary:** the three administration routes (`/ai-providers`, `/ai/capabilities`, `/ai/capabilities/mcp`) inherit the shell's `OperationalPageAccess` policy (`$monica-infra-ui`, `references/shell-and-access.md`) or an explicit `ModuleAIUIOption.AuthorizationPolicyOverride`. The chat route follows its own application access policy and partitions history using the authenticated Blazor circuit principal (unauthenticated hosts share one workspace partition).

## Operational caveats

- Chat replies and execution text use the [default Markdown policy](../../monica-ui-components/references/markdown.md#embed-markdown-and-inspect-diagrams). Chat source previews, knowledge-base previews and chunk views render raw HTML for Markdown catalog documents. Register only trusted sources in that catalog.
- **Explicit billing checks:** `/ai-providers` uses `AIConfigurationFacade.TestProviderAsync` (metadata listing) by default; `TestModelAsync` (live inference) runs only on explicit user confirmation for Chat models.
- **Chat attachments:** attach a file with the picker or paste an image or file into the composer when the browser exposes it as a clipboard file. Both inputs use the same upload limits and file validation. Image thumbnails appear in the composer and transcript, and open a full preview when selected. Unsent text drafts stay in transient browser-visit state per conversation, whereas uploaded attachments persist independently until discarded.
- **External script approval:** when a file skill requires authorization at runtime, the transcript shows its script and arguments. Approve or reject there, or open the review for source details. Closing the review leaves the request pending. Use Stop to cancel the whole turn.
- **History read barrier:** if the history catalog fails to load, the UI blocks automatic history writes until an explicit reload succeeds rather than overwriting with an empty catalog.
- **Shared viewers:** JSON tool schemas/payloads use `$monica-ui-components` (`references/json.md`), and timestamps follow `$monica-ui-components` (`references/time-display.md`).
