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
        var rows = pages.From(repository.Query, input, MapperStockItem.ProjectRows);
        return Result.Success(await rows.PageAsync(cancellationToken));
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

Pass a filtered `IQueryable<TEntity>` or a factory to `From`. Apply user and tenant restrictions in the source. A projection or asynchronous reader `(window, ct) => IAsyncEnumerable<TRow>` must preserve order and cardinality.

```csharp
var rows = pages.From(ct => CreateFilteredQueryAsync(input, ct), input, MapperStockItem.ProjectRows);
Page<StockItemRow> page = await rows.PageAsync(ct);
IAsyncEnumerable<StockItemRow> stream = rows.StreamAsync(ct);

var fields = rows.WithRequestedFields();
Page<object> selected = await fields.PageAsync(ct);
IAsyncEnumerable<object> selectedStream = fields.StreamAsync(ct);
```

- Fixed reads ignore field selection, including DTO-only export headers. An `IEntityDto<TKey>` supplies the cursor. Enrich results after the reader closes.
- For HTTP operations exposing model fields, declare `[CollectionResponse(typeof(StockItemRow))]`. `WithRequestedFields()` validates fields before opening the factory. When `HasSelection` is true, the projection bypasses the DTO reader. Expose only permitted fields. Otherwise it reads full rows. Selected and zero-total pages omit navigation metadata.
- Streams open on enumeration and apply ordering, cursor and `MaxResultCount` even when paging is disabled. They preserve repeats and skip count and offset. Finish enumeration within the repository scope before reusing its context.
- For custom reads, use `rows.GetPageWindow()` or reuse a [prepared projection](model-query.md) across sources with `SelectedPageAsync(filtered, input, projection, ct)`.

Use `CrudPageRequestDto` or implement `IHasRequestLimitedResult` and the applicable request interfaces. `From` captures pagination, sorting and features without changing the request. Keep inputs captured by the factory stable. Configure limits under `AddModelQuery(options => ...)` with `options.Pagination`. The default page size is 10. The maximum is 100,000 for `CrudPageRequestDto` and 1,000 for `LimitedResultRequestDto`. The executor applies the omitted default. A numbered page starts at 1 and takes precedence over `SkipCount`. The row offset must fit in a nonnegative `Int32`.

`Sorting` accepts comma-separated ModelQuery field names or CLR property paths with optional `asc` or `desc` directions. Registered names take precedence. A bounded page uses the entity key to break explicit sort ties. A cursor replaces the offset and resumes after the visible anchor in the effective order. An absent composite anchor yields an empty continuation.

`Features=Distinct` applies only to selected pages. They sort and count unique tuples before applying the offset. Full rows use the entity count. Explicit sort fields must be selected, and the remaining selected members break ties. Distinct pages use offset paging. For sharded stores with provider-specific projected ordering, pass `sharded: true` to `From` or `SelectedPageAsync`. A specialized query can apply the same entity ordering through `ResourceQueryOrdering<TEntity>`.

## Stage writes and downloads

Declare writes with `[CommandOperation]` and stage changes through the scoped repository. Check a body identity against the independently bound route key when both are supplied. The [execution transaction](../../monica-infra-persistence/references/transactions.md) owns commit and rollback. A flush makes generated keys available within that transaction.

For a download return `Task<Result<FileDownload>>`. The successful HTTP response owns the stream. Keep file preparation with the operation or its export collaborator.
