# Knowledge inventory and semantic retrieval

Use `KnowledgeBase.View` for the knowledge workbench and document inspection. Import, upload, update and removal require `KnowledgeBase.Manage`. Use `RAG.View` for retrieval, chunk, indexing and vector diagnostics. Grant `RAG.Manage` for indexing commands, routing changes, embedding configuration and collection maintenance. A combined workflow needs both sets of read permissions. These rules apply to scoped facades. Trusted runtime consumers use the module service abstractions.

The AI runtime uses the document catalog in `Monica.Markdown`. A host can select the separate `Monica.Markdown.UI` document browser independently of AI previews.

`AddKnowledgeBase()` provides knowledge-base metadata and document inventory without requiring embeddings or a vector store. It brings in the skill system and Markdown services. Its default document-index state and source-content stores are file-backed under `monica_data/rag/`, relative to the running application directory; replace them through the knowledge-base registration extensions only when the host needs another store. `KnowledgeBaseFacade` creates and manages bases, and `KnowledgeDocumentFacade` uploads or imports documents, previews source, and reports inventory.

For semantic search, register `AddRAG()` and choose exactly the vector-store implementation the deployment can operate. `UseVectorStoreInMemoryProvider()` is suitable for local work; `UseVectorStoreQdrantProvider(...)` or `UseVectorStoreProvider<TVectorStore>()` supplies an external/custom store. RAG composition fails if no vector-store feature is selected. In-memory vectors disappear on restart even though document metadata and source files persist. `AddRAG()` brings in knowledge-base and Markdown modules; an AI provider and matching embedding model are still required for real indexing. `AddFakeEmbeddingsModel(...)` exercises the normal AI path in development and tests.

For Qdrant protocol issues, check the resolved `CommunityToolkit.VectorData.Qdrant` and `Qdrant.Client` versions together, then exercise collection creation and search.

```csharp
builder.AddMonica(monica =>
{
    monica.AddRAG()
        .UseVectorStoreInMemoryProvider()
        .AddFakeEmbeddingsModel();
});
```

To use real embeddings, register a provider with an embedding model in the same `AddMonica` callback.

```csharp
monica.AddAI().AddOpenAIProvider(options =>
{
    options.ApiKey = builder.Configuration["AI:EmbeddingApiKey"]
        ?? throw new InvalidOperationException("Embedding API key is required.");
    options.SupportedModels = ["text-embedding-3-small"];
}, providerId: "embeddings");
```

For custom models, register matching `EmbeddingModelInfo` through `AddModel(...)` first. Advertising a model makes it available for selection. Bind it to the base in step 2.

The Console accepts Markdown (`.md`, `.markdown`) and plain text (`.txt`) up to 10 MiB per file. Use Markdown for the built-in indexers. Plain text can be stored and previewed, but indexing it requires a registered `.txt` chunker. Convert PDFs to text before importing. A rejected file or failed read preserves the draft and blocks submission until the user edits the text or selects a readable file. Changing the filename alone cannot confirm the previous content.

`KnowledgeDocumentFacade.UploadDocumentAsync(...)` accepts source text supplied by the host. A custom extension needs a matching chunker for retrieval.

## Import, index and search

1. Create a base with `KnowledgeBaseFacade.CreateAsync(id, name, description)` and check the `Result`. Configure a Markdown group and call `KnowledgeDocumentFacade.ImportMarkdownDocumentsAsync(...)`, or use `UploadDocumentAsync(...)` for source text. Both create pending inventory. Index it separately.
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

To enable knowledge tools for a chat turn, put `KnowledgeBaseSelection(ids)` under `KnowledgeBaseChatRuntimeContextKeys.KnowledgeSelection` in an `AIChatRuntimeContext`. Pass it to `ChatFacade.CreateSessionAsync(...)` or await `UpdateRuntimeContextAsync(session, runtimeContext)` and check the result before the next turn.

## Source identity and retrieval evidence

Document IDs are case-preserving `/` paths. `KnowledgeDocumentPathPolicy` rejects empty/dot segments, segment-boundary whitespace, controls, unpaired surrogates, backslashes, and ASCII drive prefixes. Uploads require one segment. Inventory resolves ordinal case-insensitive aliases; source stores use the exact resolved ID pair.

Keep `UploadedDocumentSourceRootPath` and the parent of `DocumentIndexStateStoreFilePath` private to one host owner, free of untrusted writers and planted symlinks. Serialize conflicting mutations. Custom stores must implement atomic `AddPendingDocumentStatesAsync` and non-inserting `UpdateDocumentStateIfExistsAsync`.

Keep the knowledge-base ID, document ID, `SourceKind` and `SourceGroupKey` together. Markdown reads resolve the source path within the recorded group, including the culture folder. Other groups cannot substitute. Uploaded content comes from the source store.

`SearchDocumentsAsync` ranks all candidates in the selected directory before applying `maxResults`. Set `includeContent: false` to skip body reads when searching by name and path.

`TextSearchResult.ScoreKind` describes `Score`: `VectorSimilarity` is the vector search score, while `HybridRank` is the fused ranking score and must not become a similarity percentage. `SimilarityScore` carries a separate vector score when available for a hybrid result; a missing value stays unavailable. A retrieval page must retain the submitted query, base IDs, top K, and query embedding override with its results. Editing current controls does not change an earlier result's request scope. `RAGSearchEmbeddingOverride` changes query-vector generation for that request; it does not rebind or reindex a base, and its dimensions must match each searched base's binding.

`RAGVectorStoreFacade.ValidateAsync(kbId)` checks representative persisted keys: the first and, for multi-chunk documents, last chunk of each recorded `Done` document. `WasValidated`, `HasPersistedIndexMetadata`, and missing keys distinguish checked vectors, unavailable validation, and no indexed metadata. A successful representative check is not an exhaustive vector audit. Inventory, recorded chunk counts, vector availability, and a successful search are separate evidence; after an in-memory restart, preserve durable sources and use native reindex actions to repair missing vectors.

## Knowledge & Retrieval workbenches

`AddKnowledgeBaseUI()` requires `ModuleRAG`. `AddRAGUI()` includes knowledge-base UI and adds indexing and retrieval pages. Both need an explicit vector-store selection. Use `AddKnowledgeBase()` alone for vector-free inventory. For page access see `$monica-infra-ui` → `references/shell-and-access.md`.

- Knowledge Bases compares corpus readiness and opens an independent collection at `/ai/knowledge-bases/{id}`. The collection owns source import, embedding binding, sampled vector evidence and its queue. `/ai/rag/manage?kb={id}` filters the host-wide queue while keeping vector-store and embedding diagnostics available even when the corpus is empty.
- Markdown import selects all candidates across filters. The routed queue adds the displayed eligible documents to earlier selections, including those hidden by the current filter. The standalone queue section selects all eligible documents in its collection. Clear and batch index apply only to the document keys shown as selected when the button was rendered.
- If navigation blocks a queue selection change, review the current URL and select the documents again before indexing.
- `RAGIndexingFacade.GetCollectionReadinessAsync(validateVectors: true)` samples vectors and reports validation failures separately for each collection. For progress reads pass `false`, then refresh validation after completion. Submit one batch per collection.
- Encode a collection's optional `return` route once, with query and fragment. Only corpus, queue, retrieval and chunker inventory paths are accepted. Other destinations return to the corpus.
- Retrieval skips empty and unbound collections before checking override dimensions. Inspect raw source separately from chunk boundaries. An unrouted document can still expose its stored source.
- `ChunkerFacade.GetManagementStateAsync()` includes normalized source extension counts for routed and unrouted files. Built-in chunkers expose their effective character and heading policy through `IDocumentChunker.WindowPolicy`, which registered third-party chunkers may also provide. Enable `monica.AddRAG(o => o.EnableRoutingEditing = true)` with [a managed editor](../../monica-infra-configuration/references/typed-editing.md) for `AI:ChunkerRouting` (`Monica.AI.ChunkerRouting`). Pass the reviewed `PreviewRoutingChangeAsync` result to `ApplyRoutingChangeAsync`. A stale preview fails before vector removal. After saving, affected indexed documents return to Pending for manual reindexing. Check `RequiresReview` for partial maintenance. Changing defaults directly through configuration affects future indexing only. Reindex existing documents separately in that case. Use `TestChunkerAsync` with the same source for each strategy when comparing boundaries and overlap.

## Page-owned management state

For a custom page, create one visit's state through `KnowledgeBaseManagePageStateFactory.Create(dispatch)` or `RAGManagePageStateFactory.Create(dispatch)`. Supply renderer dispatch such as `action => InvokeAsync(action)`. Detach the awaited state-change handler before disposing the returned state asynchronously. DI owns injected facades.

Bind confirmations to the selected base and document. Keep failures distinct from empty data. Use `ReloadSelectedInventoryAsync()` to retry. Read persisted totals by base ID instead of inferring them from filtered rows.

An admitted indexing batch continues on the host after navigation. Use explicit cancellation to stop it. When reopening a running batch, repeat vector validation after completion because earlier samples cover only documents already indexed.
