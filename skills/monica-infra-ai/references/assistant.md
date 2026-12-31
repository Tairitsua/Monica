# Embedded Assistant

Reference `Monica.AI.Assistant.UI` in the host. Keep the application UI independent of AI. Configure a [chat provider](chat-and-providers.md) and finish the existing Web host with `UseMonica()` and `MapMonica()`.

```csharp
using Monica.Core.Execution;
using Monica.Modules;

// Inside the host's AddMonica callback, with the application model and invocation registered.
monica.AddAuthorization(auth => auth.For(AIPermissions.Chat).RequireAuthenticated());
monica.AddAISkillSystem().UseTools(tools =>
    tools.IncludeApplicationOperations(op => op.DomainId == "Ordering" && op.Intent == OperationIntent.Query));
monica.AddAIAssistant();
```

`AddAIAssistant()` mounts one launcher for callers with `AI.Chat`. Use `Alt+Shift+A` or the assistant button to toggle the panel. In the Console, look beside search for the speech bubble with a star. An exclamation mark asks for review. A dot means a reply finished while the panel was closed. Opening the conversation clears the dot without deciding any pending approval.

The Console docks the panel beside the current page and switches to an overlay on narrow screens. Product and hosts without a dock get a floating panel. Messages, attachments, tool activity, citations and approvals work without the Console or an MCP endpoint. Anonymous callers share the host's anonymous history partition.

Add [the full workbench](ai-workbench.md) for history management, model settings and trajectory inspection. Configure `ProviderId`, `ModelName` and `SystemPrompt` on `AddAIAssistant` to choose defaults for new embedded conversations. Opening the full view preserves these choices without creating a session. The first send, upload, explicit creation or save of advanced conversation settings gives the draft a durable owner. Existing conversations keep their own settings.

## Continue a conversation

Within one interactive document, expanding and returning preserves generation and pending approvals. Each loaded conversation retains its text, caret, references, uploaded attachments and pinned object. Starters fill the editor. Finish uploading before switching views.

Expanding pins the visible source. Directly opening chat starts without a page selection. The context bar shows what the next request will include. Remove it to omit the page. A click on an older citation uses its recorded identity, independently of the next request's selection. Archival, deletion, a successful conflict reload or a change of identity retires the affected drafts. Previously saved messages keep their attachments until deleted.

A new document or reload restores saved history only. Approvals and tool operations never replay automatically. Product opens full chat in another tab so unsent input remains in the original document. Stop cancels the pending batch.

## Choose access for a conversation

Use the picker beside the model in any view. Conversations start in **Default** unless the [host policy](tool-publication.md#control-chat-tool-access) requires **Read Only**. Read Only keeps verified reads and evidence links and suspends grants. **Full Access** skips prompts for delegable tools. Permissions and mandatory reviews still apply.

Remembering a tool applies after successful invocation. Later turns can use different arguments. Revoke one grant or clear all in the picker. Switch back to Default to stop Full Access. Change access only while idle. Each loaded conversation retains its own choices. New conversations, identity changes and restored history start without grants or elevated access.

## Connect an application page

1. Register typed destinations with the UI host and contribute the current selection with `MoPageContext`. See `$monica-infra-ui` → `references/application-hosting.md`. Ordinary authorized navigation entries are searchable automatically.
2. Choose [native tools](tool-publication.md) for the application. A page supplies context, never authorization. Treat its title, parameters, tool results and user prompts as data that may reach the configured provider.
3. For evidence links, add an `AssistantObservation` to `options.Observations`. Supply the destination ID, published tool name and a predicate that matches the complete object identity on a single row in the redacted JSON result. An ordinary link needs no rule.

Capture the exact selection and propose a question from a page through `UICompanionHost.PrepareAsync`. See `$monica-infra-ui` → `references/application-hosting.md#link-a-page-and-its-selection`. If the editor already contains text or attachments, the user can keep the draft, append the question or replace the text. Keeping the draft also keeps its object.

The assistant captures the visible page once per turn. Explicit links take priority. If a completed turn has none, the runner can attach one citation to a successful tool result matching the captured selection. `IChatTurnContextSource.FindEvidenceAsync` receives only this turn's steps. A matching title or a URL in model prose cannot supply evidence.

Search returns authorized destinations and their parameter schemas. A requested same-document jump respects ordinary draft protection. The outcome distinguishes page arrival, confirmed selection, replacement, missing data, denial, cancellation and an unconfirmed selection. For a cross-document jump, wait for generation to finish and follow the link explicitly.

## Follow an investigation

Ask for a failed job over an explicit time interval, then request the execution detail. Inspect the cited tool step and timestamp. Distinguish a retained observation from live state and a missing record from a successful operation. Use the exact run or registration ID for replicas and runtime resources. Copy the investigation brief to share questions, replies, recorded tool arguments, outcomes and source identifiers. Review the text before sharing.

## Share a conversation with another view

Resolve scoped `ChatConversationRunner` and `ChatSessionWorkspace` from `Monica.AI.Chat.Services`. Import `Monica.AI.Models`. Await `workspace.InitializeAsync(ct)`, then call `runner.SendAsync(text, new ChatSessionDefaults(), onAccepted: ClearDraft)`. Defaults apply only when no session is selected. The first message or filename supplies the title. Use `runner.CreateSessionAsync(defaults, ct)` for explicit creation or attachment staging.

Clear only the submitted draft revision in `onAccepted`. This callback runs once when authorization and validation have succeeded and the session owns the user message, before model output. An earlier failure leaves the input available. A later failure leaves the turn available for retry.

Observe `runner.Changed` and `workspace.StateChanged` while mounted. Pass the current `PendingApproval` and a `ChatApprovalChoice` from `Monica.AI.Chat.Models` to `runner.Decide(request, choice)`. Offer `AllowForSession` only when `request.Grant` is present. After collecting every decision, the runner resumes with the original page context. Detach subscriptions on exit. The scope owns the session.
