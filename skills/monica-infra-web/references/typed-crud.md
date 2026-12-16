# Typed CRUD services

Derive the role's resource service from `Monica.WebApi.Crud.Services.CrudService<TEntity, TKey, TDetail, TRow, TQuery>`. Reference `Monica.WebApi.Crud`, call `monica.AddWebApiCrud()` and register the scoped repository supplying its EF store, then include the service in host type discovery. Writes require the execution transaction pipeline. The following example uses the application's stock item entity, DTOs and repository.

The discovery marker is `Monica.WebApi.Crud.Abstractions.ICrudApplicationService`. Configure `Monica.WebApi.Crud.Models.CrudControllerOption` through `configureCrud`. Its `Pagination` supplies `IOptions<AutoControllerPaginationOption>` to request validation; `LimitedResultRequestDto.ApplyDefaults` also accepts the pagination settings directly.

Pass the `IEfEntityStore<TEntity, TKey>` implementation and the scoped `ICachedServiceProvider` to the base constructor. CRUD extensions can use the protected `CachedServiceProvider` for [on-demand infrastructure](../../monica-infra-hosting/references/dependency-injection.md#scoped-infrastructure-cache). Inject business collaborators and any `ILogger<TConcreteService>` directly.

```csharp
using Monica.Core.DependencyInjection.Abstractions;

[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public static partial class MapperStockItem
{
    public static partial StockItemDetail ToDetail(StockItem entity);
    public static partial IQueryable<StockItemRow> ProjectRows(IQueryable<StockItem> query);
}

public sealed class CrudServiceStockItem(
    RepositoryStockItem repository,
    ICachedServiceProvider serviceProvider)
    : CrudService<StockItem, int, StockItemDetail, StockItemRow, CrudPageRequestDto>(repository, serviceProvider)
{
    protected override Task<StockItemDetail> ToDetailAsync(StockItem entity, CancellationToken ct)
        => Task.FromResult(MapperStockItem.ToDetail(entity));

    protected override IAsyncEnumerable<StockItemRow> ReadRowsAsync(IQueryable<StockItem> window, CancellationToken ct)
        => MapperStockItem.ProjectRows(window).AsAsyncEnumerable();

    public Task<Result> UpdateAsync(int id, RenameStockItem input)
        => UpdateEntityAsync(id, item => item.Rename(input.Description), QueryCancellationToken);
}
```

`ToDetailAsync` converts one visible entity. `ReadRowsAsync` produces one keyed row per entity, preserving the ordered query window. Apply a typed projection in SQL or enumerate the window with the supplied cancellation token for a local conversion. Check translations with the deployed EF provider. For mapper placement and Mapperly configuration, see the CRUD adapter in `$monica-application-building-blocks` (`references/model/adapters-and-support-types.md`).

## Read actions

Conventional routes strip the configured service prefix and a trailing `Async` from action names. A scalar `id`, including a nullable GUID or enum, occupies one route segment. A composite `id` expands into its public instance properties. Check acronym and digit boundaries before publishing a route. For example, `URLValue` becomes `url-value` and `OrderV2Item` becomes `order-v2Item`. See `tests/Test.Monica.Web/AutoController/ConventionalRouteTests.cs`.

| Action | Default HTTP mapping | Response |
| --- | --- | --- |
| `GetAsync(id)` | `GET {resource}/{id}` | Detail DTO in a result envelope |
| `GetListAsync(input)` | `GET {resource}` with query-string input | `Result<Page<dynamic>>` |
| `ListAsync(input)` | `POST {resource}/list` with body input | Same page contract |
| `ListStreamAsync(input, cancellationToken)` | `POST {resource}/list-stream` with body input | Bare JSON array of full or selected rows |

`CrudPageRequestDto` enables filtering, search, sorting, field selection and paging. A narrower query DTO enables the features declared by its request interfaces. Numbered pages start at 1 and take precedence over `SkipCount`. Page reads reject offsets outside the nonnegative `Int32` range before counting rows. A cursor replaces the offset for row selection. Built-in reads declare transaction mode `None`. HTTP cancellation uses `RequestAborted`. Enumerate streams within the repository's DI scope. Streams apply `MaxResultCount` and preserve repeated rows. Use page actions for totals, offset paging, distinct selection or enrichment.

`Sorting` accepts comma-separated, case-insensitive scalar [ModelQuery](model-query.md) names or CLR property paths with optional directions (`asc`/`ascending` or `desc`/`descending`). A registered name takes precedence: with `OmitNavigationPrefix`, `Name asc, Id desc` can sort by `Customer.Name` and then `Id`. Ordinary pages sort before projection, so a sort field can be omitted from the response. Distinct pages can sort only by selected fields. Null means no explicit sorting; blank clauses, unknown or ambiguous properties, indexers and method calls are rejected.

## Shape a page

`CreateFilteredQueryAsync` composes store visibility, includes, resource filters and [ModelQuery](model-query.md) terms. Use another scoped store for a history table if needed.

- **Full rows.** `ReadPageAsync(input, filtered, ct)` reads a raw typed page. Its projection overload can return alternate rows and derive a cursor when the projected type exposes the entity key. The standard action calls `EnrichPageAsync` once after the reader closes when the full-row page's total count is nonzero. Preserve row identity and order. Enrichment failures retain their status, message and metadata.
- **Continuation.** Offset sorts use the entity key to break ties. The entity cursor is the last row key. A key-only sort seeks in its requested direction. A composite sort resumes after its visible anchor with the same sort and tie-breakers. A missing composite anchor yields an empty continuation. Include the key in cursor-bearing projections and verify ordering with the deployed provider.
- **Selected fields.** `ReadFieldPageAsync(input, filtered, selection, ct)` returns the selected shape with count and null navigation metadata. Distinct selection sorts and counts tuples before applying the offset. Requested fields or aliases determine sort order and remaining tuple members break ties. Distinct pages use offset paging. When counting is skipped, the count is the number of items read. In sharded queries, pass the selection to `ApplySorting` only when executing the selected shape. A fixed-row export can still use the selection for its headers.

## Declare the supported writes

| Action | Default HTTP mapping | Persistence |
| --- | --- | --- |
| `CreateAsync` | `POST {resource}` | Construct a valid entity. `InsertEntityAsync` needs the current execution transaction and flushes to obtain its key. |
| `UpdateAsync` | `PUT {resource}/{id}` | `UpdateEntityAsync` loads a tracked detail and applies the supplied mutation once. Validate any body key against the route key, preserve protected fields and enforce concurrency through the repository. |
| `DeleteAsync` | `DELETE {resource}/{id}` | `DeleteEntityAsync` stages the repository's removal policy and acknowledges an absent row. |
| `BulkDeleteAsync` | `POST {resource}/bulk-delete` | `DeleteEntitiesAsync` stages policy-aware removal for the supplied keys. |

Use `id` for the conventional key route token. The [execution transaction](../../monica-infra-persistence/references/transactions.md) owns commit and rollback. See [CRUD collection schemas](api-documentation-and-visibility.md#crud-collection-responses) for Swagger and alternate DTO actions. Relational HTTP examples are in `tests/Test.Monica.Web/WebApi/AutoControllers/ModelQueryCrudIntegrationTests.cs`.
