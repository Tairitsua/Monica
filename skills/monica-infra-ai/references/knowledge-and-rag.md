# Knowledge inventory and semantic retrieval

Use `KnowledgeBase.View` for the knowledge workbench and document inspection. Import, upload, update and removal require `KnowledgeBase.Manage`. Use `RAG.View` for retrieval, chunk, indexing and vector diagnostics. Grant `RAG.Manage` for indexing commands, routing changes, embedding configuration and collection maintenance. A combined workflow needs both sets of read permissions. These rules apply to scoped facades. Trusted runtime consumers use the module service abstractions.

The AI runtime uses the document catalog in `Monica.Markdown`. A host can select the separate `Monica.Markdown.UI` document browser independently of AI previews.

`AddKnowledgeBase()` provides knowledge-base metadata and document inventory without requiring embeddings or a vector store. It brings in the skill system and Markdown services. Its default document-index state and source-content stores are file-backed under `monica_data/rag/`, relative to the running application directory; replace them through the knowledge-base registration extensions only when the host needs another store. `KnowledgeBaseFacade` creates and manages bases, and `KnowledgeDocumentFacade` uploads or imports documents, previews source, and reports inventory.

For semantic search, register `AddRAG()` and choose exactly the vector-store implementation the deployment can operate. `UseVectorStoreInMemoryProvider()` is suitable for local work; `UseVectorStoreQdrantProvider(...)` or `UseVectorStoreProvider<TVectorStore>()` supplies an external/custom store. RAG composition fails if no vector-store feature is selected. In-memory vectors disappear on restart even though document metadata and source files persist. `AddRAG()` brings in knowledge-base and Markdown modules; an AI provider and matching embedding model are still required for real indexing. `AddFakeEmbeddingsModel(...)` exercises the normal AI path in development and tests.

The built-in vector providers use `Microsoft.Extensions.VectorData` contracts with `CommunityToolkit.VectorData.InMemory` and `CommunityToolkit.VectorData.Qdrant`. Read the current versions from `Monica.AI.csproj`; examples using the former Semantic Kernel vector connectors are obsolete. Provider selection does not change the lifetime of the source store or make in-memory vectors durable. When investigating protocol compatibility, inspect the installed connector and `Qdrant.Client` versions together, then exercise a real collection and search through the facade.

```csharp
builder.AddMonica(monica =>
{
    monica.AddRAG()
        .UseVectorStoreInMemoryProvider()
        .AddFakeEmbeddingsModel();
});
```

For real embeddings, register an AI provider that advertises an embedding model. Inside the same `AddMonica(...)` callback, the following adds a separate provider alongside any existing chat provider; select the deployment's vector store through the methods above:

```csharp
monica.AddAI().AddOpenAIProvider(options =>
{
    options.ApiKey = builder.Configuration["AI:EmbeddingApiKey"]
        ?? throw new InvalidOperationException("Embedding API key is required.");
    options.SupportedModels = ["text-embedding-3-small"];
}, providerId: "embeddings");
```

`text-embedding-3-small` is an embedding entry in Monica's reserved model catalog. For a custom model, register matching `EmbeddingModelInfo` through `AddModel(...)` before referencing it. Advertising only chat models does not supply an embedding generator. Use provider ID `embeddings` and the advertised model name in step 2 below; registering the provider does not select it for a knowledge base. Registration and model-kind checks are in `src/AI/Monica.AI/Modules/ModuleAI.cs`, `src/AI/Monica.AI/Providers/OpenAI/OpenAIReservedModels.cs`, and `src/AI/Monica.AI/Providers/OpenAI/OpenAIProvider.cs`.

The Console upload dialog reads source text up to 10 MiB. A failed read preserves the draft and blocks submission until the user edits the text or selects a readable file. Filename changes alone cannot confirm the previous content.

The application workflow is:

1. Create a base with `KnowledgeBaseFacade.CreateAsync(id, name, description)` and check the `Result` result. Import selected Markdown documents with `KnowledgeDocumentFacade.ImportMarkdownDocumentsAsync(...)` after configuring a Markdown document group, or use `UploadDocumentAsync(...)` for source text. Uploads and imports add pending inventory; they do not index vectors. The former `RAGIndexingFacade.AddDocumentsAsync` bypass has been removed; use these inventory operations instead.
2. Select an available embedding provider/model for that base with `EmbeddingModelFacade.GetEmbeddingModelsAsync()` and `SetKnowledgeBaseEmbeddingModelAsync(kbId, providerId, modelName)`. The binding belongs to the knowledge base. Changing it with the default `clearIndex: true` clears existing index state and requires reindexing.
3. Read document IDs from `KnowledgeDocumentFacade.GetDocumentInventoryAsync(kbId)`. Use `RAGIndexingFacade.IndexDocumentAsync(kbId, documentId)` for one queued document or `StartBatchAsync(kbId)` for a tracked batch. `QueueDocumentForReindexAsync` and `QueueKnowledgeBaseForReindexAsync` reset existing work when content or indexing policy changes. Inspect each returned `Result`; a pending or failed document is not searchable merely because it appears in inventory.
4. Query with scoped `RAGSearchFacade.SearchAsync(query, knowledgeBaseIds, topK, ct: cancellationToken)`. It returns `Result<IReadOnlyList<TextSearchResult>>`; the default `topK` is 5. Pass only the bases the caller may search. `RAGIndexingFacade.GetDocumentChunksAsync(...)` helps inspect source/chunk correspondence when results look wrong.

```csharp
var search = await ragSearch.SearchAsync(
    "How are orders approved?", ["orders"], ct: cancellationToken);
if (search.IsFailure())
    throw new InvalidOperationException(search.Message);
var hits = search.Data
    ?? throw new InvalidOperationException("A successful search must include its result collection.");
foreach (var hit in hits)
    Console.WriteLine(hit);
```

## Source identity and retrieval evidence

Document IDs are case-preserving `/` paths. `KnowledgeDocumentPathPolicy` rejects empty/dot segments, segment-boundary whitespace, controls, unpaired surrogates, backslashes, and ASCII drive prefixes. Uploads require one segment. Inventory resolves ordinal case-insensitive aliases; source stores use the exact resolved ID pair.

Breaking layout: `_v2/kb-{id}/{sha256-lower-hex-of-UTF8-path}.txt` under `UploadedDocumentSourceRootPath`; old files are neither read nor migrated. That root and the parent of `DocumentIndexStateStoreFilePath` must be private host-owned storage without untrusted writers or manually planted symlinks. Use one host owner and serialize conflicting mutations. Custom state stores must implement atomic `AddPendingDocumentStatesAsync` and non-inserting `UpdateDocumentStateIfExistsAsync`.

Keep the knowledge-base ID, document ID, `SourceKind` and `SourceGroupKey` together. Markdown reads resolve the source path within the recorded group, including the culture folder. Other groups cannot substitute. Uploaded content comes from the source store.

`SearchDocumentsAsync` ranks all candidates in the selected directory before applying `maxResults`. Set `includeContent: false` to skip body reads when searching by name and path.

`TextSearchResult.ScoreKind` describes `Score`: `VectorSimilarity` is the vector search score, while `HybridRank` is the fused ranking score and must not become a similarity percentage. `SimilarityScore` carries a separate vector score when available for a hybrid result; a missing value stays unavailable. A retrieval page must retain the submitted query, base IDs, top K, and query embedding override with its results. Editing current controls does not change an earlier result's request scope. `RAGSearchEmbeddingOverride` changes query-vector generation for that request; it does not rebind or reindex a base, and its dimensions must match each searched base's binding.

`RAGVectorStoreFacade.ValidateAsync(kbId)` checks representative persisted keys: the first and, for multi-chunk documents, last chunk of each recorded `Done` document. `WasValidated`, `HasPersistedIndexMetadata`, and missing keys distinguish checked vectors, unavailable validation, and no indexed metadata. A successful representative check is not an exhaustive vector audit. Inventory, recorded chunk counts, vector availability, and a successful search are separate evidence; after an in-memory restart, preserve durable sources and use native reindex actions to repair missing vectors.

## Knowledge & Retrieval workbenches

- Knowledge Bases compares corpus readiness and opens an independent collection at `/ai/knowledge-bases/{id}`. The collection owns source import, embedding binding, sampled vector evidence and its queue. `/ai/rag/manage?kb={id}` filters the host-wide queue while keeping vector-store and embedding diagnostics available even when the corpus is empty.
- Markdown import selects all candidates across filters. The routed queue adds the displayed eligible documents to earlier selections, including those hidden by the current filter. The standalone queue section selects all eligible documents in its collection. Clear and batch index apply only to the document keys shown as selected when the button was rendered.
- The routed queue waits for the URL to reflect edits before enabling batch indexing. A navigation veto keeps the visible selection pending. Edit it again to request the revised selection, or navigate away to discard it. The queue never retries a veto on a timer. Browser history takes precedence over pending edits, and a fragment-only move preserves the current anchor.
- `RAGIndexingFacade.GetCollectionReadinessAsync(validateVectors: true)` captures inventories and current host batch observations. Its bounded collection reads retain per-collection validation failures without treating them as missing document data. Queue pollers can pass `validateVectors: false` for lightweight progress reads, then request a new sample after a batch completes. Submit one batch per collection. UI batch execution owns a service scope until completion and navigation leaves it running.
- Collection links encode an optional `return` as an application route, including its query and fragment. Under a host mounted at `/lab/`, returning to `/ai/rag/manage?kb=manuals` resolves to `/lab/ai/rag/manage?kb=manuals`. Encode the return value once. Only the corpus, queue, retrieval and chunker inventory paths are valid. An unrelated path or external URL returns to the corpus.
- The knowledge workspace loads keyboard effects when a navigable group or evidence sheet appears. Arrow keys and Home/End move between visible group entries. Space opens quick evidence on a corpus lane. Escape closes its sheet and restores focus to the opener when available. The chunk reader exposes the source text as a named region in the tab order for keyboard scrolling.
- Retrieval preflight derives its scope from recorded indexed documents, the configured binding and representative vectors. Empty and unbound collections are skipped before override dimension validation. Inspect matched chunks, raw source and diagnostics in the side sheet. The source entry opens on the raw tab and shares the boundary reader. An unrouted document can still expose its stored source with a diagnostic on the boundary tab. Requested scope, sampled boundary evidence and returned hits are separate observations.
- `ChunkerFacade.GetManagementStateAsync()` includes normalized source extension counts for routed and unrouted files. Built-in chunkers expose their effective character and heading policy through `IDocumentChunker.WindowPolicy`, which registered third-party chunkers may also provide. Routing impact counts indexed documents across collections. Applying a change returns affected documents to Pending and leaves batch admission with the operator. Use `TestChunkerAsync` with the same source for each strategy when comparing boundaries and overlap.

## Page-owned management state

`KnowledgeBaseManagePageStateFactory.Create(dispatch)` and `RAGManagePageStateFactory.Create(dispatch)` create independent state for each routed visit. Pass the page's renderer dispatch, such as `action => InvokeAsync(action)`, subscribe to the awaited `Func<Task>` state-change event, and detach it before awaiting state disposal. The page implements `IAsyncDisposable` and owns the returned state and private RAG poller; injected facades and UI services remain owned by the container. Migrate former direct scoped-state injection to these factories rather than manually disposing circuit-owned state.

Retirement rejects new work, cancels and drains actual producers and renderer publication, and closes owned dialogs. Selection generation checks reject late data even when selection changes A → B → A. Commands capture the originating base/document before confirmation or other awaits. `IsRetired` lets a page-local focus wrapper reject a late focus request after awaited selection; it must also confirm that the intended base remains selected. `ReloadSelectedInventoryAsync()` retries the inventory through the same tracked lifetime. Catalog, inventory/queue, and vector-validation errors remain explicit; an unavailable read must not be presented as an empty successful result. Successful selected inventory and queue refreshes reload persisted base metadata by ID rather than inferring aggregate chunks from filtered or preview rows.

An admitted indexing batch is owned by the host coordinator. Leaving its page stops that visit's polling and publication, but does not cancel the batch. The management page starts it without linking the route token and retains the explicit batch-cancel action. Keep cancellable visit reads separate from admitted durable indexing commands; drain a single-document command's actual producer after retirement while suppressing retired UI updates.

When reopening a running batch, the first vector validation may describe only the documents already indexed. The page's existing poller takes a final inventory receipt after the batch settles and refreshes vector evidence once for that still-current generation. Do not treat an earlier successful validation as the completed batch's count, or add another polling loop for this refresh.

`AddKnowledgeBaseUI()` requires the shared UI foundation for native Markdown source previews and URL resolution. `AddRAGUI()` requires that UI module transitively; its chunk previews use the same parsed block rendering and preserve source-range overlap highlighting. Registering the backend `AddMarkdown()` catalog alone does not provide UI services.

`AddKnowledgeBaseUI()` supplies inventory pages but also requires `ModuleRAG`; `AddRAGUI()` adds indexing/search pages and depends on knowledge-base UI. Both UI paths therefore need a vector-store selection even when the immediate page is inventory. `AddKnowledgeBase()` alone is the vector-free inventory path. UI registrations do not choose the provider, embedding model, or persistence medium. Use `$monica-infra-ui` for shell and page access. To let a chat turn's knowledge tools consider selected bases, pass an `AIChatRuntimeContext` containing `KnowledgeBaseChatRuntimeContextKeys.KnowledgeSelection` and a `KnowledgeBaseSelection(ids)` to `ChatFacade.CreateSessionAsync(...)`, or call `UpdateRuntimeContext(...)` before the next turn. The AI UI builds this context from its selected base IDs. Document inventory alone does not make a chat turn retrieve from it.

Source: `src/AI/Monica.AI/Modules/ModuleKnowledgeBase.cs` and `ModuleRAG.cs`; `src/AI/Monica.AI/KnowledgeBase/Facades/KnowledgeBaseFacade.cs` and `KnowledgeDocumentFacade.cs`; `src/AI/Monica.AI/RAG/Facades/EmbeddingModelFacade.cs`, `RAGIndexingFacade.cs`, `RAGVectorStoreFacade.cs`, and `RAGSearchFacade.cs`; `src/AI/Monica.AI/RAG/Services/Support/MarkdownDocumentResolver.cs`, `BatchIndexCoordinator.cs`, and `ChunkViewCoordinator.cs`; `src/AI/Monica.AI/RAG/Services/RAGSearchService.cs` and `RAGVectorStoreService.cs`; `src/AI/Monica.AI/KnowledgeBase/Models/KnowledgeBaseChatRuntimeContextKeys.cs`; `src/AI/Monica.AI.UI/UIKnowledgeBase/State/KnowledgeBaseManagePageStateFactory.cs`; `src/AI/Monica.AI.UI/UIRAG/State/RAGManagePageStateFactory.cs`; `src/AI/Monica.AI.UI/Shared/Support/KnowledgePageSession.cs`; and `src/AI/Monica.AI.UI/Pages/RAGDebugPage.razor.cs`.
