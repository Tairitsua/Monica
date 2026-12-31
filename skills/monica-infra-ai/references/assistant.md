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

The launcher appears in both UI documents for callers with `AI.Chat`. Product can run alone. Add [full chat](ai-workbench.md) for history management, attachments and detailed trajectory inspection. Set provider, model or system prompt on `AddAIAssistant` for new sessions. Existing sessions retain their settings. Anonymous callers share the host's anonymous history partition.

## Connect an application page

1. Register typed destinations with the UI host and contribute the current selection with `MoPageContext`. See `$monica-infra-ui` → `references/application-hosting.md`. Ordinary authorized navigation entries are searchable automatically.
2. Choose [native tools](tool-publication.md) for the application. A page supplies context, never authorization. Treat its title, parameters, tool results and user prompts as data that may reach the configured provider.
3. For evidence links, add an `AssistantObservation` to `options.Observations`. Supply the destination ID, published tool name and a predicate that matches the complete object identity on a single row in the redacted JSON result. An ordinary link needs no rule.

The assistant captures the current page once per turn. Pin a selection to keep investigating it after moving away, or remove it to omit page context. Search returns available destinations and their parameter schemas. A requested same-document jump uses normal draft protection. The result distinguishes page arrival, confirmed selection, replacement, missing data, denial, cancellation and an unconfirmed selection. A cross-document jump is offered as a link. Wait for the reply to finish and open the link to restore the saved session in the other document.

## Follow an investigation

Ask for a failed job over an explicit time interval, then request the execution detail. Inspect the cited tool step and timestamp. Distinguish a retained observation from live state and a missing record from a successful operation. Use the exact run or registration ID for replicas and runtime resources. Copy the investigation brief to share questions, replies, recorded tool arguments, outcomes and source identifiers. Review the text before sharing.

The launcher and full Chat share one request per circuit. Switching views preserves generation and approvals. Stop cancels the entire pending batch. A new document restores saved history without replaying actions.

## Share a conversation with another view

Resolve scoped `ChatConversationRunner` and `ChatSessionWorkspace` from `Monica.AI.Chat.Services`. Import `Monica.AI.Models`. Await `workspace.InitializeAsync(ct)`, then call `runner.SendAsync(text, new ChatSessionDefaults(), onAccepted: ClearDraft)`. Defaults apply only when no session is selected. The first message or filename supplies the title. Use `runner.CreateSessionAsync(defaults, ct)` for explicit creation or attachment staging.

Observe `runner.Changed` and `workspace.StateChanged` while mounted. Pass the current `PendingApproval` to `runner.Decide(request, approved)`. After collecting every decision, the runner resumes with the original page context. Detach subscriptions on exit. The scope owns the session.
