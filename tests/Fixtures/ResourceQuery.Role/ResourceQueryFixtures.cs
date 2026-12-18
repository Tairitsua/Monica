using Monica.Application.Abstractions;
using Monica.Core.Execution;
using global::ApplicationModel.Domain;
using Microsoft.EntityFrameworkCore;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Annotations;
using Monica.ApplicationModel.ModelQuery.Models;
using Monica.ApplicationModel.Models;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.Results;
using Monica.ModelQuery.Abstractions;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Extensions;
using Monica.Repository.Persistence.Services;
using Monica.Repository.Queries.Abstractions;
using Monica.Repository.UnitOfWork.Abstractions;

[assembly: ApplicationRole("ordering.resource-query-probe", DomainId.Ordering)]

namespace Test.Monica.WebApi.ResourceQueries;

public sealed class ResourceQueryRow : Entity<int>, IHasSoftDelete
{
    [QueryField(QueryNames = new[] { "code" })]
    public string Number { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    public string Carrier { get; set; } = string.Empty;
    [QueryField(QueryNames = new[] { "removed" })]
    public bool IsDeleted { get; set; }
}

public sealed class ResourceQueryDto : EntityDto<int>, IHasDtoSequenceNumber
{
    public string Number { get; set; } = string.Empty;
    public int? Num { get; set; }
}

public sealed record ResourceQueryDetail(string Number, string Region, string Carrier);

public sealed class ResourceQueryContext(DbContextOptions<ResourceQueryContext> options, ICachedServiceProvider services)
    : RepositoryDbContext<ResourceQueryContext>(options, services)
{
    public DbSet<ResourceQueryRow> Rows => Set<ResourceQueryRow>();
    public DbSet<UuidCursorRow> UuidRows => Set<UuidCursorRow>();
}

public sealed class ResourceQueryRepository(ResourceQueryContext context)
    : EfRepository<ResourceQueryContext, ResourceQueryRow, int>(context);

public sealed class ResourceQueryFixtureManifest : IApplicationManifest
{
    public const string RoleId = "ordering.resource-query-probe";

    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [new(nameof(DomainId.Ordering), typeof(DomainDeclaration).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [new(RoleId, nameof(DomainId.Ordering), typeof(ResourceQueryFixtureManifest).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        OperationCatalog.FromAssemblies([typeof(ResourceQueryFixtureManifest).Assembly]).Operations
            .Where(operation => operation.Binding?.ImplementationType.Namespace == typeof(ResourceQueryFixtureManifest).Namespace)
            .ToArray();

    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
}

public sealed class ResourceResourceQueryFixture(
    ResourceQueryRepository repository,
    IModelQuery<ResourceQueryRow> modelQuery,
    IResourceQueryExecutor<ResourceQueryRow> pages) : ResourceService
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "model-query-crud/records")]
    [CollectionResponse(typeof(ResourceQueryDto))]
    public async Task<Result<Page<object>>> GetListAsync(CrudPageRequestDto input, CancellationToken ct)
    {
        var selection = input.GetFieldSelection();
        if (selection is not null) modelQuery.ResolveFields(selection);
        var filtered = Filter(input);
        if (selection is not null) return Result.Success(await pages.SelectedPageAsync(filtered, input, selection, ct));

        var page = await pages.PageAsync(filtered, input, ReadRows, ct);
        if (page.TotalCount == 0) return Result.Success(new Page<object>(0, []));
        var enriched = await EnrichPageAsync(input, page.Items, ct);
        return enriched.IsFailure() ? Result.FromFailure<Page<object>>(enriched)
            : Result.Success(new Page<object>(page.TotalCount, enriched.Data!, page.CurrentPage, page.PageSize, page.Cursor));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "model-query-crud/model-query-fixture/list-stream")]
    [CollectionResponse(typeof(ResourceQueryDto))]
    public IAsyncEnumerable<object> ListStreamAsync(CrudPageRequestDto input, CancellationToken ct)
        => pages.StreamAsync(_ => Task.FromResult(Filter(input)), input, ReadRows, input.GetFieldSelection(), ct);

    private IQueryable<ResourceQueryRow> Filter(CrudPageRequestDto input)
    {
        var query = repository.Query;
        if (input.Filter is { Length: > 0 } filterText)
        {
            var filter = modelQuery.ParseFilter(filterText);
            if (filter.ReferencedFields.Any(field => field.ReflectionName == nameof(ResourceQueryRow.IsDeleted)))
                query = query.IncludeSoftDeleted();
            query = modelQuery.ApplyFilter(query, filter);
        }
        if (input.SearchText is { Length: > 0 } search)
            query = modelQuery.ApplySearch(query, search, input.SearchFields);
        return query;
    }

    private static IAsyncEnumerable<ResourceQueryDto> ReadRows(IQueryable<ResourceQueryRow> window, CancellationToken ct)
        => window.Select(row => new ResourceQueryDto { Id = row.Id, Number = row.Number }).AsAsyncEnumerable();

    private static Task<Result<IReadOnlyList<ResourceQueryDto>>> EnrichPageAsync(CrudPageRequestDto input,
        IReadOnlyList<ResourceQueryDto> rows, CancellationToken ct)
    {
        if (rows.Any(row => row.Number == "deny"))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<ResourceQueryDto>>("Enrichment refused.", ResultStatus.Conflict)
                .SetMetadata("field", "number"));
        }

        IReadOnlyList<ResourceQueryDto> enriched = rows.Select(row => new ResourceQueryDto
        {
            Id = row.Id, Number = $"enriched:{row.Number}", Num = row.Num
        }).ToArray();
        return Task.FromResult(Result.Success(enriched));
    }

}

public sealed class UuidCursorRow : Entity<Guid>;
public sealed class UuidCursorDto : EntityDto<Guid>;
public sealed class UuidCursorRepository(ResourceQueryContext context)
    : EfRepository<ResourceQueryContext, UuidCursorRow, Guid>(context);

public sealed class ResourceUuidCursorFixture(UuidCursorRepository repository, IResourceQueryExecutor<UuidCursorRow> pages) : ResourceService
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "uuid-cursor/records")]
    public async Task<Result<Page<UuidCursorDto>>> GetListAsync(CrudPageRequestDto input, CancellationToken ct)
        => Result.Success(await pages.PageAsync(repository.Query, input,
            (window, _) => window.Select(row => new UuidCursorDto { Id = row.Id }).AsAsyncEnumerable(), ct));
}

public sealed record CatalogCreateInput(string Number, string Region, string Carrier, bool RollBack = false);
public sealed record CatalogUpdateInput(string Number);
public sealed record CatalogExportRow(string Number);

public sealed class ResourceCatalogFixture(ResourceQueryRepository repository,
    IResourceQueryExecutor<ResourceQueryRow> pages, IUnitOfWorkManager unitOfWork) : ResourceService
{
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "api/catalog-fixture/{id}")]
    public async Task<Result<ResourceQueryDetail>> GetAsync(int id, CancellationToken ct)
    {
        var entity = await repository.Query.FirstOrDefaultAsync(row => row.Id == id, ct);
        return entity is null
            ? Result.Failure<ResourceQueryDetail>("The requested data was not found.")
            : Result.Success(new ResourceQueryDetail(entity.Number, entity.Region, entity.Carrier));
    }

    [CommandOperation]
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(ResourceQueryContext)])]
    [PublicHttp(ApiHttpMethod.Post, "api/catalog-fixture")]
    public async Task<Result> CreateAsync(CatalogCreateInput input, CancellationToken ct)
    {
        var entity = new ResourceQueryRow
        {
            Number = input.Number, Region = input.Region, Carrier = input.Carrier
        };
        repository.Add(entity);
        await unitOfWork.Current!.FlushAsync(ct);
        if (input.RollBack) throw new InvalidOperationException("Fail after generating the key.");
        return Result.Success().WithMessage($"Created successfully: {entity.Id}");
    }

    [CommandOperation]
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(ResourceQueryContext)])]
    [PublicHttp(ApiHttpMethod.Put, "api/catalog-fixture/{id}")]
    public async Task<Result> UpdateAsync(int id, CatalogUpdateInput input, CancellationToken ct)
    {
        var entity = await repository.GetAsync(id, ct);
        entity.Number = input.Number;
        return Result.Success().WithMessage($"Updated successfully: {id}");
    }

    [CommandOperation]
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(ResourceQueryContext)])]
    [PublicHttp(ApiHttpMethod.Delete, "api/catalog-fixture/{id}")]
    public async Task<Result> DeleteAsync(int id, CancellationToken ct)
    {
        var entity = await repository.FindAsync(id, ct);
        if (entity is not null) repository.Remove(entity);
        return Result.Success().WithMessage($"Deleted successfully: {id}");
    }

    [CommandOperation]
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(ResourceQueryContext)])]
    [PublicHttp(ApiHttpMethod.Post, "api/catalog-fixture/bulk-delete")]
    public async Task<Result> BulkDeleteAsync(CrudBulkDeleteRequestDto<int> input, CancellationToken ct)
    {
        await repository.RemoveByIdsAsync(input.Ids, ct);
        return Result.Success().WithMessage($"Deleted successfully: {string.Join(",", input.Ids)}");
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "api/catalog-fixture")]
    [CollectionResponse(typeof(ResourceQueryDto))]
    public Task<Result<Page<object>>> GetListAsync(CrudPageRequestDto input, CancellationToken ct)
        => ReadListAsync(input, ct);

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "api/catalog-fixture/list")]
    [CollectionResponse(typeof(ResourceQueryDto))]
    public Task<Result<Page<object>>> ListAsync(CrudPageRequestDto input, CancellationToken ct)
        => ReadListAsync(input, ct);

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "api/catalog-fixture/list-stream")]
    [CollectionResponse(typeof(ResourceQueryDto))]
    public IAsyncEnumerable<object> ListStreamAsync(CrudPageRequestDto input, CancellationToken ct)
        => pages.StreamAsync(_ => Task.FromResult(repository.Query), input, ReadRows, input.GetFieldSelection(), ct);

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "api/catalog-fixture/alternate")]
    [CollectionResponse(typeof(CatalogExportRow))]
    public async Task<Result<Page<object>>> GetAlternateAsync(CrudPageRequestDto input, CancellationToken ct)
    {
        var selection = input.GetFieldSelection();
        if (selection is not null)
            return Result.Success(await pages.SelectedPageAsync(repository.Query, input, selection, ct));

        var page = await pages.PageAsync(repository.Query, input, (window, _) => ProjectExport(window).AsAsyncEnumerable(), ct);
        return Result.Success(new Page<object>(page.TotalCount, page.Items, page.CurrentPage, page.PageSize, page.Cursor));
    }

    private async Task<Result<Page<object>>> ReadListAsync(CrudPageRequestDto input, CancellationToken ct)
    {
        var selection = input.GetFieldSelection();
        if (selection is not null)
            return Result.Success(await pages.SelectedPageAsync(repository.Query, input, selection, ct));

        var page = await pages.PageAsync(repository.Query, input, ReadRows, ct);
        return Result.Success(new Page<object>(page.TotalCount, page.Items, page.CurrentPage, page.PageSize, page.Cursor));
    }

    private static IAsyncEnumerable<ResourceQueryDto> ReadRows(IQueryable<ResourceQueryRow> window, CancellationToken ct)
        => window.Select(row => new ResourceQueryDto { Id = row.Id, Number = row.Number }).AsAsyncEnumerable();

    private static IQueryable<CatalogExportRow> ProjectExport(IQueryable<ResourceQueryRow> query)
        => query.Select(row => new CatalogExportRow(row.Number));
}
