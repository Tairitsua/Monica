# Chat, providers, and history

Register `AddAI()` and at least one provider inside `builder.AddMonica(...)`, then resolve scoped `ChatFacade`, `ChatHistoryFacade`, `ChatAttachmentFacade`, and `AIConfigurationFacade` from DI.

## Register providers and models

```csharp
builder.AddMonica(monica =>
{
    monica.AddAI()
        .AddOpenAIProvider(options =>
        {
            options.ApiKey = builder.Configuration["AI:ApiKey"] ?? "";
            options.SupportedModels = ["gpt-4o-mini"];
        });
});
```

- Supported registrations: `AddOpenAIProvider(...)`, `AddAnthropicProvider(...)`, `AddProvider<TProvider>(...)`, and `AddFakeProvider(...)` (development). Use `ResolveHostModels` / `ResolveHostOpenAiProviders` on `ModuleAIOption` to supply baseline defaults from host services (captured once at startup).
- **Custom models & validation:** register models outside the built-in catalog via `AddModel(...)` before referencing them in `SupportedModels`, and keep provider IDs stable so persisted sessions resolve. Invalid provider/model startup configs disable the affected provider by default (`ModuleAIOption.ConfigurationValidationMode = Disable`; set `Throw` to fail startup). Runtime edits always validate strictly.
- **SDK alignment caveat:** keep `Microsoft.Extensions.AI.OpenAI` aligned with the `OpenAI` SDK version (e.g., adapter `10.10.1` for OpenAI `2.14.0`; `10.10.0` can throw `TypeLoadException` on Responses MCP types).
- **Responses image inputs:** enable image input on the selected model and use an endpoint that accepts Responses image items. Monica supplies `detail: "auto"` when the caller leaves it unset.
- **Cache counters:** the workbench shows cache reuse from the provider's cached-input token count. A reported zero means the provider reported no cached tokens for that request. Cache eligibility depends on the provider's shared-prefix rules.
- **Optional discovery endpoint:** `AddAIEndpoints().MapAIEndpoints()` exposes provider discovery at `/ai/providers` only (not a chat streaming API).

## Stream chat sessions, history, and attachments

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
- **Approval pauses:** a `ChatCompletedEvent` with `AwaitingApproval` pauses execution; resume with `ContinueApprovalAsync(...)` or stop with `CancelAsync(...)`. `EditMessageAsync`, `RetryMessageAsync`, `UpdateSettings`, and `UpdateRuntimeContext` affect subsequent turns only.
- **History persistence:** direct callers own writes—read `ChatHistoryFacade.GetCatalogAsync()` for the current revision and pass `expectedRevision` to `SaveSessionAsync(session, expectedRevision)` (inspect `IsPersisted` / `IsConflict`). Default `FileChatHistoryProvider` stores files under `ModuleAIOption.StorageRootPath` (`monica_data/ai` relative to working directory; set an absolute path in production) partitioned by `IChatUserIdentityAccessor` and `ModuleAIOption.WorkspaceId` (default `"default"`). Replace via `UseChatHistoryProvider<TProvider, TPartitionResolver>()`.
- **Attachments:** persist the session first, upload via `ChatAttachmentFacade.UploadAsync(...)`, and send `ChatContentPart.FromAttachment(...)` inside `ChatUserInput` (plain-string overloads are text-only). Defaults: `MaxChatAttachmentBytes = 20 MiB`, `MaxExtractedDocumentCharacters = 200,000` (overlong documents are rejected, not truncated).

## Runtime provider configuration and probes

- Use `AIConfigurationFacade.GetAsync()` to read credential-free effective settings and their `expectedRevision`, passing that revision to `UpsertProviderAsync`, `RemoveProviderAsync`, or `ResetProviderAsync` (stale revisions fail without overwriting; `UpsertProviderAsync` replaces the full provider override).
- **Credentials & reset trap:** API keys are protected by the host's Data Protection key ring (keep it durable). Passing `null`/empty preserves the stored key; `clearApiKey: true` clears it without falling back to the code key; `ResetProviderAsync` deletes the persisted override and **restores** the code baseline including its credential.
- **Metadata vs billing probes:** `AIConfigurationFacade.TestProviderAsync` and `DiscoverModelsAsync` list models without inference billing (listing failure does not prove inference is broken). `TestModelAsync` and `ProviderFacade.TestProviderAsync` run live inference and may incur usage charges.
- For the companion UI pages and authorization, see [AI workbench](ai-workbench.md).
