# Publish resource operations

Declare read and write methods in a role-owned `ResourceService`. Each method declares its intent and HTTP binding. The operation owns access policy, includes, projection, and business rules.

```csharp
builder.AddMonica(monica =>
{
    monica.AddRepository()
        .AddResourceQueries()
        .AddRepositoryDbContext<StockDbContext>((_, db) => db.UseSqlite(connectionString));
    monica.AddApplicationEndpoints();
});
```

The host supplies the [role catalog and deployment](endpoints-and-execution.md). The example uses an application-owned repository and projection.

```csharp
internal sealed class ResourceStockItem(
    RepositoryStockItem repository,
    IResourceQueryExecutor<StockItem> pages) : ResourceService
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "api/v1/stock-items")]
    public async Task<Result<Page<StockItemRow>>> ListAsync(
        CrudPageRequestDto input, CancellationToken cancellationToken)
    {
        var page = await pages.PageAsync(repository.Query, input,
            (window, _) => MapperStockItem.ProjectRows(window).AsAsyncEnumerable(),
            cancellationToken);
        return Result.Success(page);
    }

    [CommandOperation]
    [PublicHttp(ApiHttpMethod.Put, "api/v1/stock-items/{id}")]
    public async Task<Result> UpdateAsync(int id, RenameStockItem input, CancellationToken cancellationToken)
    {
        var item = await repository.GetAsync(id, cancellationToken);
        item.Rename(input.Description);
        return Result.Success();
    }
}
```

## Shape reads

For a fixed response, pass a filtered `IQueryable<TEntity>` to `PageAsync<TRow>` as above. It always reads full rows and ignores field selection. Preserve order and cardinality in the reader. A row implementing `IEntityDto<TKey>` supplies the cursor. Enrich the result after the reader closes.

For HTTP clients that can choose columns, supply a query factory and a full-row reader. Use `[CollectionResponse(typeof(StockItemRow))]` to document the full row. Keep published domain APIs strongly typed.

```csharp
Task<IQueryable<StockItem>> CreateQuery(CancellationToken ct) => Task.FromResult<IQueryable<StockItem>>(repository.Query);
IAsyncEnumerable<StockItemRow> ReadRows(IQueryable<StockItem> window, CancellationToken ct) =>
    MapperStockItem.ProjectRows(window).AsAsyncEnumerable();

var page = await pages.PageAsync(CreateQuery, input, ReadRows, cancellationToken);
```

- Both the factory overload and `pages.StreamAsync(CreateQuery, input, ReadRows, cancellationToken)` validate `IFieldSelectionRequest` before opening the query. A selection bypasses the full-row reader. A selected page returns count and items only. An empty page with zero total also omits navigation metadata.
- Streaming opens the query on enumeration, applies `MaxResultCount` and preserves repeated rows. Return the stream from an `IAsyncEnumerable<T>` operation in the request scope.
- When full rows need different sources or enrichment, prepare a [field projection](model-query.md) once for the selected branch. Pass it to `SelectedPageAsync(filtered, input, projection, cancellationToken)`.

Use `CrudPageRequestDto` or include the request interfaces the operation supports. Configure limits under `AddModelQuery(options => ...)` with `options.Pagination`. The default page size is 10. The maximum is 100,000 for `CrudPageRequestDto` and 1,000 for `LimitedResultRequestDto`. The executor applies the omitted default. A numbered page starts at 1 and takes precedence over `SkipCount`. The row offset must fit in a nonnegative `Int32`.

`Sorting` accepts comma-separated ModelQuery field names or CLR property paths with optional `asc` or `desc` directions. Registered names take precedence. A bounded page uses the entity key to break explicit sort ties. A cursor replaces the offset and resumes after the visible anchor in the effective order. An absent composite anchor yields an empty continuation.

Distinct selected pages sort and count unique tuples before applying the offset. Explicit sort fields must be selected, and the remaining selected members break ties. Distinct pages use offset paging. For sharded stores with provider-specific projected ordering, pass `sharded: true` to the factory overload, selected page or stream. A specialized query can apply the same entity ordering through `ResourceQueryOrdering<TEntity>`.

## Stage writes and downloads

Declare writes with `[CommandOperation]` and stage changes through the scoped repository. Check a body identity against the independently bound route key when both are supplied. The [execution transaction](../../monica-infra-persistence/references/transactions.md) owns commit and rollback. A flush makes generated keys available within that transaction.

For a download return `Task<Result<FileDownload>>`. The successful HTTP response owns the stream. Keep file preparation with the operation or its export collaborator.
