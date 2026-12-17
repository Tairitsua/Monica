# Publish resource operations

Declare read and write methods in a role-owned `[OperationGroup]`. Each method declares its intent and HTTP binding. The operation owns access policy, includes, projection, and business rules.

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
[OperationGroup("api/v1/stock-items")]
internal sealed class OperationStockItem(
    RepositoryStockItem repository,
    IResourceQueryExecutor<StockItem> pages)
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "", Binding = ApiRequestBinding.Query)]
    public async Task<Result<Page<StockItemRow>>> ListAsync(
        CrudPageRequestDto input, CancellationToken cancellationToken)
    {
        var page = await pages.PageAsync(repository.Query, input,
            (window, _) => MapperStockItem.ProjectRows(window).AsAsyncEnumerable(),
            cancellationToken);
        return Result.Success(page);
    }

    [CommandOperation]
    [PublicHttp(ApiHttpMethod.Put, "{id}")]
    public async Task<Result> UpdateAsync(int id, RenameStockItem input, CancellationToken cancellationToken)
    {
        var item = await repository.GetAsync(id, cancellationToken);
        item.Rename(input.Description);
        return Result.Success();
    }
}
```

## Shape reads

- `PageAsync` applies the request's order and window to a filtered EF Core query. The projection preserves row order and cardinality. A row implementing `IEntityDto<TKey>` supplies the cursor. Enrich the result after the query reader closes.
- `SelectedPageAsync` accepts a [ModelQuery](model-query.md) field selection and returns `Page<object>` with count and items. Use it for runtime-selected HTTP columns. Keep published application contracts strongly typed. Use `[CollectionResponse(typeof(StockItemRow))]` to document the full row alongside selected-field objects.
- `StreamAsync` validates field selection and streams full or selected rows in the request scope. It applies `MaxResultCount` and preserves repeated rows. Publish it in an `IAsyncEnumerable<T>` operation for a JSON array response.

Use `CrudPageRequestDto` or include the request interfaces the operation supports. Configure limits under `AddModelQuery(options => ...)` with `options.Pagination`. The default page size is 10. The maximum is 100,000 for `CrudPageRequestDto` and 1,000 for `LimitedResultRequestDto`. The executor applies the omitted default. A numbered page starts at 1 and takes precedence over `SkipCount`. The row offset must fit in a nonnegative `Int32`.

`Sorting` accepts comma-separated ModelQuery field names or CLR property paths with optional `asc` or `desc` directions. Registered names take precedence. A bounded page uses the entity key to break explicit sort ties. A cursor replaces the offset and resumes after the visible anchor in the effective order. An absent composite anchor yields an empty continuation.

Distinct selected pages sort and count unique tuples before applying the offset. Explicit sort fields must be selected, and the remaining selected members break ties. Distinct pages use offset paging. For sharded stores with provider-specific projected ordering, pass `IsShardingTable` to the selected page or stream. A specialized query can apply the same entity ordering through `ResourceQueryOrdering<TEntity>`.

## Stage writes and downloads

Declare writes with `[CommandOperation]` and stage changes through the scoped repository. Check a body identity against the independently bound route key when both are supplied. The [execution transaction](../../monica-infra-persistence/references/transactions.md) owns commit and rollback. A flush makes generated keys available within that transaction.

For a download return `Task<Result<FileDownload>>`. The successful HTTP response owns the stream. Keep file preparation with the operation or its export collaborator. Relational checks live in `tests/Test.Monica.Web/WebApi/ResourceQueries/ResourceQueryIntegrationTests.cs`.
