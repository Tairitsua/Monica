# Chat, providers, and history

Register `AddAI()` with at least one provider. Grant `AI.Chat` for the scoped `ChatFacade`, `ChatHistoryFacade` and `ChatAttachmentFacade`. Unconfigured permissions deny access. This example assumes the host has configured authentication.

## Register providers and models

```csharp
builder.AddMonica(monica =>
{
    monica.AddAuthorization(auth => auth.For(AIPermissions.Chat).RequireAuthenticated());
    monica.AddAI()
        .AddOpenAIProvider(options =>
        {
            options.ApiKey = builder.Configuration["AI:ApiKey"]
                ?? throw new InvalidOperationException("AI:ApiKey is required.");
            options.SupportedModels = ["gpt-4o-mini"];
        });
});
```

- Supported registrations: `AddOpenAIProvider(...)`, `AddAnthropicProvider(...)`, `AddProvider<TProvider>(...)`, and `AddFakeProvider(...)` (development). Register the host baseline with `AddModel` or inline provider models. An override replaces one provider and its entire catalog.
- **Custom models & validation:** register models outside the built-in catalog via `AddModel(...)` before referencing them in `SupportedModels`, and keep provider IDs stable so persisted sessions resolve. Invalid provider/model startup configs disable the affected provider by default (`ModuleAIOption.ConfigurationValidationMode = Disable`; set `Throw` to fail startup). Runtime edits always validate strictly.
- If provider startup raises `TypeLoadException` on Responses MCP types, check the resolved `Microsoft.Extensions.AI.OpenAI` and `OpenAI` versions together.
- **Responses image inputs:** enable image input on the selected model and use an endpoint that accepts Responses image items. Monica supplies `detail: "auto"` when the caller leaves it unset.
- **Cache counters:** the workbench shows cache reuse from the provider's cached-input token count. A reported zero means the provider reported no cached tokens for that request. Cache eligibility depends on the provider's shared-prefix rules.
- For optional provider discovery, register `monica.AddAIEndpoints()` in a web host and grant `AI.View` for `GET /ai/providers`. Use `MapAIEndpoints(prefix)` on that registration to change the default `/ai` prefix. Chat streaming uses the facade.

## Stream chat sessions, history, and attachments

Resolve `chat` as `ChatFacade` in the caller's scope. Dispose the session after its last turn.

```csharp
var created = await chat.CreateSessionAsync(ct: cancellationToken);
if (created.IsFailure() || created.Data is not { } session)
    throw new InvalidOperationException(created.Message);

await using (session)
{
    await foreach (var next in chat.SendMessageStreamingAsync(session, "Summarize the order", cancellationToken))
    {
        if (next.IsFailure() || next.Data is not { } update)
            throw new InvalidOperationException(next.Message);
        if (update is ChatTextDeltaEvent delta)
            Console.Write(delta.Text);
    }
}
```

- Cancelling the caller token or stopping a session during generation marks the turn `Cancelled`. If the provider cancels independently, the stream ends with a failure result and both the turn and model request are `Failed`. Check each result even after receiving partial text.
- Collect each `ChatApprovalRequestEvent` by `ApprovalId` until `ChatCompletedEvent.AwaitingApproval` is true. Show the actual `ToolName`, redacted JSON `Arguments` and optional `SkillScript` origin. Use `CallId` to correlate the tool record.
- Obtain an explicit decision per request and enumerate `chat.ContinueApprovalsAsync(session, decisions, cancellationToken)` as another stream. Submit every pending ID exactly once in one batch. For one call, pass `[new ChatApprovalDecision(request.ApprovalId, choice)]`. Use `ChatApprovalChoice.Reject`, `AllowOnce`, or `AllowForSession` when `request.Grant` is present. A grant takes effect on subsequent turns after successful invocation. A later round can request further approvals. Use `chat.CancelAsync(session)` to abandon the entire pending batch without executing it.
- Await `UpdateSettingsAsync(session, settings)` or `UpdateRuntimeContextAsync(session, runtimeContext)` and check the result before the next turn. `EditMessageAsync` discards the following branch and generates a new response. `RetryMessageAsync` reuses the original text and attachments under current settings. Enumerate both as streams.
- **History persistence:** direct callers own writes—read `ChatHistoryFacade.GetCatalogAsync()` for the current revision and pass `expectedRevision` to `SaveSessionAsync(session, expectedRevision)` (inspect `IsPersisted` / `IsConflict`). Default `FileChatHistoryProvider` stores files under `ModuleAIOption.StorageRootPath` (`monica_data/ai` relative to working directory; set an absolute path in production) partitioned by `IChatUserIdentityAccessor` and `ModuleAIOption.WorkspaceId` (default `"default"`). Replace via `UseChatHistoryProvider<TProvider, TPartitionResolver>()`.
- **Attachments:** persist the session first, upload via `ChatAttachmentFacade.UploadAsync(...)`, and send `ChatContentPart.FromAttachment(...)` inside `ChatUserInput` (plain-string overloads are text-only). Defaults: `MaxChatAttachmentBytes = 20 MiB`, `MaxExtractedDocumentCharacters = 200,000` (overlong documents are rejected, not truncated).

Use `ChatSessionDefaults.AccessMode` for a user choice made before creation, or `session.SetAccessMode(mode)` on an idle session. Read `session.ToolGrants` and call `session.RevokeToolGrant(grant)` to forget one, or omit the argument to forget all. The [host access ceiling and tool policy](tool-publication.md#control-chat-tool-access) apply on every turn. Access and grants are transient. `ChatToolExecution.Approval` is durable evidence only.

## Runtime provider configuration and probes

Code registrations work without storage. To enable editing, register `monica.AddAI(options => options.EnableProviderEditing = true)` and `monica.AddConfiguration(plan)` with a write target. AI declares `OptionsAIProviders` at `AI:Settings` with definition key `Monica.AI.Providers`. A host may instead supply an `IOptionsEditor<OptionsAIProviders>` and an `IOptionsMonitor<OptionsAIProviders>` backed by the same source. See [typed editing](../../monica-infra-configuration/references/typed-editing.md).

Grant `AI.View` to inspect the scoped `AIConfigurationFacade` catalog. Connection details, writes and probes require `AI.Manage`. The managed editor additionally enforces `Configuration.View` on reads and `Configuration.Edit` on writes. Missing configuration read access leaves the public catalog available.

- Keep the `EditRevision` returned by `AIConfigurationFacade.GetAsync()` with the open form. Null means read-only. Pass the captured token to `UpsertProviderAsync`, `RemoveProviderAsync` or `ResetProviderAsync`. Reload on conflict. A successful save with warnings is already committed. The provider snapshot adds a review message when the [write impact](../../monica-infra-configuration/references/runtime-changes.md#review-write-impact) is `NeedsReview` or `RestartRequired`. Check the active provider and change history before relying on the change. `Revision` tracks only the running provider generation. New acquisitions use the new generation while active sessions retain their leases.
- Protect the Data Protection key ring and share it with a common application name across replicas. Enter keys through the AI form. The editor writes ciphertext separately from model metadata in one audited revision. Empty input preserves the key. `clearApiKey: true` suppresses the code credential. Reset restores the complete code baseline including its key.
- **Metadata vs billing probes:** `AIConfigurationFacade.TestProviderAsync` and `DiscoverModelsAsync` list models without inference billing (listing failure does not prove inference is broken). `TestModelAsync` and `ProviderFacade.TestProviderAsync` run live inference and may incur usage charges.
- For the companion UI pages and authorization, see [AI workbench](ai-workbench.md).
