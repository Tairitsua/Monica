using System.Net;
using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Monica.WebApi.Swagger.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Annotations;
using Monica.ModelQuery.Exceptions;
using Monica.ModelQuery.Models;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Models;
using Xunit;

using Microsoft.AspNetCore.Routing;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Repository.Persistence.Extensions;
using Monica.Repository.Queries.Abstractions;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.WebApi.ApplicationEndpoints;
using global::ApplicationModel.Domain;

namespace Test.Monica.WebApi.ResourceQueries;

public sealed class ResourceQueryIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EfResourceQueriesAndSwaggerCanBeComposedIndependently(bool enableQueries)
    {
        await using var host = await new CompositionFactory(enableQueries)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var modules = host.Application.Modules;
        Assert.Equal(!enableQueries, modules.IsRegistered(typeof(ModuleSwagger)));
        Assert.Equal(enableQueries, modules.IsRegistered(typeof(ModuleRepository)));
        if (!enableQueries) return;

        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        Assert.NotNull(scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>());
        Assert.Single(host.Services.GetServices<IModelQueryLikeExpressionTranslator>());
        var request = new LimitedResultRequestDto();
        Assert.Empty(request.Validate(new ValidationContext(request, host.Services, null)));
        Assert.Equal(ModelQueryPaginationDefaults.DefaultResultCount, request.MaxResultCount);
        var pagination = host.Services.GetRequiredService<IOptions<ModelQueryPaginationOptions>>().Value;
        Assert.Equal(17, request.GetMaxResultCount(pagination));
        Assert.Equal(ModelQueryPaginationDefaults.DefaultResultCount, request.MaxResultCount);
        request.MaxResultCount = 3;
        Assert.Equal(3, request.GetMaxResultCount(pagination));
    }

    private sealed class CompositionFactory(bool enableQueries) : MonicaTestApplicationFactory<ResourceQueryIntegrationTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            if (enableQueries)
            {
                builder.AddModelQuery(options => options.Pagination.DefaultResultCount = 17);
                builder.AddRepository().AddResourceQueries();
            }
            else
            {
                builder.AddSwagger();
            }
        }
    }

    [Fact]
    public async Task RequestProjection_ShouldValidateBeforeOpeningAnySourceAndStayFixedDuringStreaming()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: token);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, ct) =>
        {
            db.Rows.Add(new ResourceQueryRow { Id = 1, Number = "A" });
            return await db.SaveChangesAsync(ct);
        }, token);
        await using var scope = host.CreateScope(token);
        var pages = scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>();
        var repository = scope.Resolve<ResourceQueryRepository>();
        var opened = 0;
        Task<IQueryable<ResourceQueryRow>> Open(CancellationToken ct)
        {
            Assert.Equal(token, ct);
            opened++;
            return Task.FromResult(repository.Query);
        }
        static IAsyncEnumerable<object> UnexpectedReader(IQueryable<ResourceQueryRow> _, CancellationToken ct)
            => throw new InvalidOperationException("A field projection must bypass the row reader.");

        var input = new CrudPageRequestDto { IncludeFields = ["missing"] };
        var invalid = pages.From(Open, input, UnexpectedReader);
        Assert.Throws<ModelQueryNormalizationException>(() => invalid.WithRequestedFields());
        input.IncludeFields = ["code"];
        var stream = pages.From(Open, input, UnexpectedReader).WithRequestedFields().StreamAsync(token);
        Assert.Equal(0, opened);
        input.IncludeFields = ["missing"];
        var row = Assert.Single(await stream.ToListAsync(token));
        Assert.Equal("A", row.GetType().GetProperty(nameof(ResourceQueryRow.Number))!.GetValue(row));
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task PreparedSelection_ShouldRejectDistinctCursorBeforeOpeningTheSource()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await using var scope = host.CreateScope(ct);
        var pages = scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>();
        var input = new CrudPageRequestDto { IncludeFields = ["code"], Cursor = "1", Features = "Distinct" };
        var rows = pages.From(_ => throw new InvalidOperationException("Unexpected source access."), input,
            query => query.Select(row => new ResourceQueryDto { Id = row.Id }));
        var selected = rows.WithRequestedFields();
        Assert.True(selected.HasSelection);
        await Assert.ThrowsAsync<ModelQueryNormalizationException>(() => selected.PageAsync(ct));
        Assert.Null(input.SkipCount);
    }

    [Fact]
    public async Task TypedRows_ShouldIgnoreRequestedFieldsAndCountAllMatchesEvenWithDistinct()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(new ResourceQueryRow { Id = 1, Number = "A" }, new ResourceQueryRow { Id = 2, Number = "A" },
                new ResourceQueryRow { Id = 3, Number = "B" });
            return await db.SaveChangesAsync(token);
        }, ct);
        await using var scope = host.CreateScope(ct);
        var pages = scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>();
        var repository = scope.Resolve<ResourceQueryRepository>();
        var input = new CrudPageRequestDto { IncludeFields = ["code"], Features = "Distinct", MaxResultCount = 1, Sorting = "Id" };
        static IQueryable<ResourceQueryDto> Project(IQueryable<ResourceQueryRow> rows)
            => rows.Select(row => new ResourceQueryDto { Id = row.Id, Number = row.Number });

        var rows = pages.From(_ => Task.FromResult(repository.Query), input, Project);
        var stream = rows.StreamAsync(ct);
        var first = await rows.PageAsync(ct);
        Assert.Equal(3, first.TotalCount);
        Assert.True(first.HasNext);
        Assert.Equal(1, Assert.Single(first.Items).Id);
        Assert.Null(input.Page);
        Assert.Null(input.SkipCount);

        input.Sorting = "code";
        input.Page = 4;
        input.MaxResultCount = 2;
        Assert.Equal(1, Assert.Single(await stream.ToListAsync(ct)).Id);
        Assert.Equal(1, (await rows.PageAsync(ct)).PageSize);
        input.MaxResultCount = 1;
        var empty = await pages.From(repository.Query, input, Project).PageAsync(ct);
        Assert.Empty(empty.Items);
        Assert.Equal(3, empty.TotalCount);
        Assert.Null(input.SkipCount);

        input.Page = 1;
        var selected = await pages.From(repository.Query, input, Project).WithRequestedFields().PageAsync(ct);
        Assert.Equal(2, selected.TotalCount);
        Assert.Null(selected.CurrentPage);
        Assert.IsNotType<ResourceQueryDto>(Assert.Single(selected.Items));
        input.IncludeFields = null;
        var full = await pages.From(repository.Query, input, Project).WithRequestedFields().PageAsync(ct);
        Assert.Equal(3, full.TotalCount);
        Assert.IsType<ResourceQueryDto>(Assert.Single(full.Items));
    }

    [Fact]
    public async Task RequestPage_ShouldPreserveRowNumbersCursorAndEmptyPageSemantics()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: token);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, ct) =>
        {
            db.Rows.AddRange(new ResourceQueryRow { Id = 1 }, new ResourceQueryRow { Id = 2 });
            return await db.SaveChangesAsync(ct);
        }, token);
        await using var scope = host.CreateScope(token);
        var pages = scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>();
        var repository = scope.Resolve<ResourceQueryRepository>();
        var input = new CrudPageRequestDto { Page = 2, MaxResultCount = 1, Sorting = "id" };
        static IAsyncEnumerable<ResourceQueryDto> Read(IQueryable<ResourceQueryRow> window, CancellationToken _)
            => window.Select(row => new ResourceQueryDto { Id = row.Id }).AsAsyncEnumerable();
        var page = await pages.From(_ => Task.FromResult(repository.Query), input, Read).WithRequestedFields().PageAsync(token);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.CurrentPage);
        Assert.Equal(1, page.PageSize);
        Assert.Equal("2", page.Cursor);
        Assert.Equal(2, Assert.IsType<ResourceQueryDto>(Assert.Single(page.Items)).Num);

        var empty = await pages.From(_ => Task.FromResult(repository.Query.Where(row => false)), input, Read)
            .WithRequestedFields().PageAsync(token);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalCount);
        Assert.Null(empty.CurrentPage);
        Assert.Null(empty.PageSize);
        Assert.Null(empty.Cursor);
    }

    [Fact]
    public async Task GetList_WhenPageWouldWrap_ShouldRejectItBeforeReadingAnyRows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        const string route = "/model-query-crud/records?MaxResultCount=20&Page=";
        foreach (var page in new[] { 0, -1, 214748366 })
        {
            using var full = await client.GetAsync(route + page, ct);
            using var fields = await client.GetAsync(route + page + "&IncludeFields=Id", ct);
            Assert.Equal(HttpStatusCode.BadRequest, full.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, fields.StatusCode);
        }

        using var invalidSkip = await client.GetAsync("/model-query-crud/records?SkipCount=-1", ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidSkip.StatusCode);
        using var last = await client.GetAsync(route + 107374183, ct);
        using var disabled = await client.GetAsync(route + "0&DisablePage=true", ct);
        last.EnsureSuccessStatusCode();
        disabled.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task GetList_WhenUuidCursorIsContinued_ShouldReadEveryRowOnceWithTheRelationalProvider()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: token);
        Guid[] ids =
        [
            Guid.Parse("019a8c82-1d00-7000-8000-000000002329"),
            Guid.Parse("67ef9c86-f704-4d65-b3bf-f89d602ee1a9"),
            Guid.Parse("f74192cb-dbcf-4884-921a-b4a2c69982be")
        ];
        await host.SeedAsync<ResourceQueryContext, int>(async (db, ct) =>
        {
            db.UuidRows.AddRange(ids.Select(id => new UuidCursorRow { Id = id }));
            return await db.SaveChangesAsync(ct);
        }, token);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

        using var first = await client.GetAsync("/uuid-cursor/records?MaxResultCount=2", token);
        first.EnsureSuccessStatusCode();
        using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync(token));
        var firstPage = firstJson.RootElement.GetProperty("data");
        Assert.Equal(3, firstPage.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { ids[2], ids[1] }, firstPage.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()));
        Assert.Equal(ids[1].ToString("D"), firstPage.GetProperty("cursor").GetString());

        using var second = await client.GetAsync("/uuid-cursor/records?MaxResultCount=2&SkipCount=2&Cursor=" + ids[1].ToString("D"), token);
        second.EnsureSuccessStatusCode();
        using var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync(token));
        Assert.Equal(ids[0], Assert.Single(secondJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("/model-query-crud/records")]
    [InlineData("/model-query-crud/records?DisablePage=true")]
    [InlineData("/model-query-crud/records?DisablePage=true&IncludeFields=code")]
    [InlineData("/model-query-crud/records?IncludeFields=code&Features=Distinct")]
    [InlineData("/api/catalog-fixture/1")]
    public async Task CrudRead_WhenHttpRequestIsAborted_ShouldCancelThePendingDatabaseRead(string route)
    {
        var token = TestContext.Current.CancellationToken;
        var observer = new BlockReadUntilCancelled();
        await using var host = await new ResourceQueryFactory(observer).CreateAsync(cancellationToken: token);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        observer.Enabled = true;
        var response = client.GetAsync(route, cancellation.Token);
        try
        {
            var first = await Task.WhenAny(observer.Entered.Task, response).WaitAsync(TimeSpan.FromSeconds(5), token);
            if (first == response)
            {
                using var unexpected = await response;
                Assert.Fail($"The request returned before reaching the database: {unexpected.StatusCode}, {await unexpected.Content.ReadAsStringAsync(token)}");
            }
            var databaseToken = await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(databaseToken.CanBeCanceled);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => response);
            await observer.Exited.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(databaseToken.IsCancellationRequested);
        }
        finally
        {
            observer.Release.TrySetResult();
            await cancellation.CancelAsync();
        }
    }

    private sealed class BlockReadUntilCancelled : DbCommandInterceptor
    {
        public bool Enabled { get; set; }
        public TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Enabled) return result;
            Entered.TrySetResult(cancellationToken);
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                Exited.TrySetResult();
            }
            return result;
        }
    }

    [Fact]
    public async Task GetList_WhenFilteringSearchingAndSelectingFields_ShouldUseThePublishedRequestContract()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: token);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, cancellationToken) =>
        {
            db.Rows.AddRange(
                new ResourceQueryRow { Id = 1, Number = "AX100", Region = "north", Carrier = "Bluebird" },
                new ResourceQueryRow { Id = 2, Number = "AX200", Region = "north", Carrier = "Redbird" },
                new ResourceQueryRow { Id = 3, Number = "AX300", Region = "south", Carrier = "O'HAIR" },
                new ResourceQueryRow { Id = 4, Number = "AX400", Region = "north", Carrier = "Bluebird", IsDeleted = true });
            await db.SaveChangesAsync(cancellationToken);
            return 0;
        }, token);

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var selected = await client.GetAsync(
            "/model-query-crud/records?Filter=Region%20%3D%20%22north%22&SearchText=AX1&SearchFields=code&SearchFields=Carrier&IncludeFields=code&IncludeFields=Carrier",
            token);
        var selectedBody = await selected.Content.ReadAsStringAsync(token);
        Assert.True(selected.StatusCode == HttpStatusCode.OK, selectedBody);
        using var selectedJson = JsonDocument.Parse(selectedBody);
        var selectedItems = selectedJson.RootElement.GetProperty("data").GetProperty("items");
        var row = Assert.Single(selectedItems.EnumerateArray());
        Assert.Equal("AX100", row.GetProperty("number").GetString());
        Assert.Equal("Bluebird", row.GetProperty("carrier").GetString());
        Assert.False(row.TryGetProperty("region", out _));

        using var except = await client.GetAsync(
            "/model-query-crud/records?Filter=Region%20%3D%20%22north%22&ExcludeFields=Region",
            token);
        var exceptBody = await except.Content.ReadAsStringAsync(token);
        Assert.True(except.StatusCode == HttpStatusCode.OK, exceptBody);
        using var exceptJson = JsonDocument.Parse(exceptBody);
        var exceptItems = exceptJson.RootElement.GetProperty("data").GetProperty("items");
        Assert.Equal(2, exceptItems.GetArrayLength());
        foreach (var item in exceptItems.EnumerateArray())
        {
            Assert.True(item.TryGetProperty("number", out _));
            Assert.True(item.TryGetProperty("carrier", out _));
            Assert.False(item.TryGetProperty("region", out _));
        }

        using var combined = await client.GetAsync(
            "/model-query-crud/records?Filter=Region%20%3D%20%22north%22&SearchText=AX_00" +
            "&SearchFields=code&SearchFields=Carrier&ExcludeFields=Region&ExcludeFields=Carrier", token);
        var combinedBody = await combined.Content.ReadAsStringAsync(token);
        Assert.True(combined.StatusCode == HttpStatusCode.OK, combinedBody);
        using var combinedJson = JsonDocument.Parse(combinedBody);
        var combinedItems = combinedJson.RootElement.GetProperty("data").GetProperty("items");
        Assert.Equal(2, combinedItems.GetArrayLength());
        foreach (var item in combinedItems.EnumerateArray())
        {
            Assert.True(item.TryGetProperty("number", out _));
            Assert.False(item.TryGetProperty("region", out _));
            Assert.False(item.TryGetProperty("carrier", out _));
        }

        using var wildcard = await client.GetAsync(
            "/model-query-crud/records?SearchText=A%25_00&SearchFields=code&IncludeFields=code", token);
        var wildcardBody = await wildcard.Content.ReadAsStringAsync(token);
        Assert.True(wildcard.StatusCode == HttpStatusCode.OK, wildcardBody);
        using var wildcardJson = JsonDocument.Parse(wildcardBody);
        Assert.Equal(3, wildcardJson.RootElement.GetProperty("data").GetProperty("items").GetArrayLength());

        using var quoted = await client.GetAsync(
            "/model-query-crud/records?SearchText=O%27HAIR&SearchFields=Carrier&IncludeFields=code", token);
        var quotedBody = await quoted.Content.ReadAsStringAsync(token);
        Assert.True(quoted.StatusCode == HttpStatusCode.OK, quotedBody);
        using var quotedJson = JsonDocument.Parse(quotedBody);
        var quotedRow = Assert.Single(quotedJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("AX300", quotedRow.GetProperty("number").GetString());

        using var numeric = await client.GetAsync("/model-query-crud/records?IncludeFields=code&Filter=" +
            Uri.EscapeDataString("Id in \"1,3\" and Id like \"3\""), token);
        numeric.EnsureSuccessStatusCode();
        using var numericJson = JsonDocument.Parse(await numeric.Content.ReadAsStringAsync(token));
        Assert.Equal("AX300", Assert.Single(numericJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray())
            .GetProperty("number").GetString());

        using var deleted = await client.GetAsync(
            "/model-query-crud/records?Filter=removed%20%3D%20%22true%22&IncludeFields=code", token);
        var deletedBody = await deleted.Content.ReadAsStringAsync(token);
        Assert.True(deleted.StatusCode == HttpStatusCode.OK, deletedBody);
        using var deletedJson = JsonDocument.Parse(deletedBody);
        var deletedRow = Assert.Single(deletedJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("AX400", deletedRow.GetProperty("number").GetString());

        using var unknown = await client.GetAsync(
            "/model-query-crud/records?Filter=Region%20%3D%20%22absent%22&IncludeFields=missing", token);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("missing", await unknown.Content.ReadAsStringAsync(token));

        using var blankSearch = await client.GetAsync("/model-query-crud/records?SearchText=AX&SearchFields=", token);
        Assert.Equal(HttpStatusCode.BadRequest, blankSearch.StatusCode);

        using var conflicting = await client.GetAsync("/model-query-crud/records?IncludeFields=code&ExcludeFields=Carrier", token);
        Assert.Equal(HttpStatusCode.BadRequest, conflicting.StatusCode);
    }

    [Theory]
    [InlineData("Id desc", 4, 3, 2, 1)]
    [InlineData("Id asc", 1, 2, 3, 4)]
    [InlineData("CoDe desc, region asc", 2, 4, 1, 3)]
    [InlineData("Region desc, Number asc", 1, 3, 2, 4)]
    [InlineData("region DESCENDING, number ASCENDING", 1, 3, 2, 4)]
    [InlineData("number.length desc, id ascending", 1, 2, 3, 4)]
    public async Task Cursor_ShouldContinueTheEffectiveOrder(string sorting, params int[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(
                new ResourceQueryRow { Id = 1, Region = "B", Number = "M" },
                new ResourceQueryRow { Id = 2, Region = "A", Number = "Z" },
                new ResourceQueryRow { Id = 3, Region = "B", Number = "M" },
                new ResourceQueryRow { Id = 4, Region = "A", Number = "Z" });
            return await db.SaveChangesAsync(token);
        }, ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        var url = "/model-query-crud/records?MaxResultCount=2&Sorting=" + Uri.EscapeDataString(sorting);
        var cursor = "";
        var ids = new List<int>();
        for (var page = 0; page < 3; page++)
        {
            using var response = await client.GetAsync(url + cursor, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = json.RootElement.GetProperty("data");
            ids.AddRange(data.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetInt32()));
            if (page < 2) cursor = "&Cursor=" + data.GetProperty("cursor").GetString();
        }
        Assert.Equal(expected, ids);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Id,")]
    [InlineData("Id,,Region")]
    [InlineData(",Id")]
    [InlineData("Id backwards")]
    [InlineData("Id asc extra")]
    [InlineData("Missing")]
    [InlineData("Number..Length")]
    [InlineData("Number.Chars")]
    [InlineData("Number.ToString()")]
    public async Task GetList_WhenSortingIsInvalid_ShouldRejectItEvenForAnEmptySource(string sorting)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await using var scope = host.CreateScope(ct);
        var repository = scope.Resolve<ResourceQueryRepository>();
        var pages = scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>();
        var input = new CrudPageRequestDto { Sorting = sorting };
        await Assert.ThrowsAsync<ModelQueryNormalizationException>(() => pages.From(
            repository.Query, input, window => window).PageAsync(ct));
        input.Features = "Distinct";
        await Assert.ThrowsAsync<ModelQueryNormalizationException>(() => pages.SelectedPageAsync(
            repository.Query, input, scope.Resolve<IModelQuery<ResourceQueryRow>>().CreateProjection(FieldSelection.Include("Id")), ct));

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        var uri = "/model-query-crud/records?Sorting=" + Uri.EscapeDataString(sorting);
        using var response = await client.GetAsync(uri, ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var distinct = await client.GetAsync(uri + "&IncludeFields=Id&Features=Distinct", ct);
        Assert.Equal(HttpStatusCode.BadRequest, distinct.StatusCode);
    }

    [Fact]
    public async Task GetList_WhenSortingByAnUnselectedAlias_ShouldOrderEntitiesButRejectDistinctTuples()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: token);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, cancellationToken) =>
        {
            db.Rows.AddRange(new ResourceQueryRow { Id = 1, Number = "Z" },
                new ResourceQueryRow { Id = 2, Number = "A" });
            return await db.SaveChangesAsync(cancellationToken);
        }, token);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        const string url = "/model-query-crud/records?IncludeFields=Id&Sorting=code&MaxResultCount=1";

        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var row = Assert.Single(json.RootElement.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal(2, row.GetProperty("id").GetInt32());
        Assert.False(row.TryGetProperty("number", out _));

        using var distinct = await client.GetAsync(url + "&Features=Distinct", token);
        Assert.Equal(HttpStatusCode.BadRequest, distinct.StatusCode);
    }

    [Fact]
    public async Task DistinctPages_ShouldSortTheSelectedTupleBeforeApplyingTheOffset()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(
                new ResourceQueryRow { Id = 1, Number = "B", Region = "west" },
                new ResourceQueryRow { Id = 2, Number = "A", Region = "north" },
                new ResourceQueryRow { Id = 3, Number = "C", Region = "south" },
                new ResourceQueryRow { Id = 4, Number = "B", Region = "east" },
                new ResourceQueryRow { Id = 5, Number = "B", Region = "east" });
            return await db.SaveChangesAsync(token);
        }, ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        const string url = "/model-query-crud/records?IncludeFields=code&Features=Distinct&MaxResultCount=1&Sorting=";
        (string Window, string Number)[] windows =
            [("Page=1", "C"), ("Page=2", "B"), ("Page=3", "A"), ("SkipCount=1", "B"), ("Page=1&SkipCount=2", "C")];
        foreach (var (window, number) in windows)
        {
            using var response = await client.GetAsync($"{url}code%20desc&{window}", ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(3, data.GetProperty("totalCount").GetInt32());
            Assert.Equal(number, Assert.Single(data.GetProperty("items").EnumerateArray()).GetProperty("number").GetString());
        }
        using var invalid = await client.GetAsync(url + "Region", ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        const string tupleUrl = "/model-query-crud/records?IncludeFields=code&IncludeFields=Region&Features=Distinct&MaxResultCount=1&Sorting=code%20desc";
        foreach (var (page, number, region) in new[] { (1, "C", "south"), (2, "B", "east"), (3, "B", "west"), (4, "A", "north") })
        {
            using var response = await client.GetAsync($"{tupleUrl}&Page={page}", ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(4, data.GetProperty("totalCount").GetInt32());
            var row = Assert.Single(data.GetProperty("items").EnumerateArray());
            Assert.Equal(number, row.GetProperty("number").GetString());
            Assert.Equal(region, row.GetProperty("region").GetString());
        }
    }

    [Fact]
    public async Task GetList_WhenSortingTiedRows_ShouldPreservePagingAndEnrichOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(
                new ResourceQueryRow { Id = 10, Number = "A", Region = "north", Carrier = "shared" },
                new ResourceQueryRow { Id = 20, Number = "B", Region = "north", Carrier = "shared" },
                new ResourceQueryRow { Id = 30, Number = "C", Region = "north", Carrier = "other" },
                new ResourceQueryRow { Id = 40, Number = "deny", Region = "south", Carrier = "other" });
            return await db.SaveChangesAsync(token);
        }, ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

        using var accepted = await client.GetAsync("/model-query-crud/records?Sorting=Region&Page=2&MaxResultCount=1", ct);
        accepted.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(ct));
        var page = json.RootElement.GetProperty("data");
        var row = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("enriched:B", row.GetProperty("number").GetString());
        Assert.Equal(2, row.GetProperty("num").GetInt32());
        Assert.Equal(4, page.GetProperty("totalCount").GetInt32());
        Assert.Equal("20", page.GetProperty("cursor").GetString());
        Assert.Equal(2, page.GetProperty("currentPage").GetInt32());
        Assert.Equal(1, page.GetProperty("pageSize").GetInt32());

        using var distinct = await client.GetAsync("/model-query-crud/records?IncludeFields=Carrier&Features=Distinct&MaxResultCount=1", ct);
        distinct.EnsureSuccessStatusCode();
        using var distinctJson = JsonDocument.Parse(await distinct.Content.ReadAsStringAsync(ct));
        var selectedPage = distinctJson.RootElement.GetProperty("data");
        Assert.Equal(2, selectedPage.GetProperty("totalCount").GetInt32());
        Assert.Single(Assert.Single(selectedPage.GetProperty("items").EnumerateArray()).EnumerateObject());
        Assert.True(!selectedPage.TryGetProperty("cursor", out var cursor) || cursor.ValueKind == JsonValueKind.Null);

        using var denied = await client.GetAsync("/model-query-crud/records?SearchText=deny&SearchFields=code", ct);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        using var deniedJson = JsonDocument.Parse(await denied.Content.ReadAsStringAsync(ct));
        Assert.Equal("Enrichment refused.", deniedJson.RootElement.GetProperty("message").GetString());
        Assert.Equal("number", deniedJson.RootElement.GetProperty("metadata").GetProperty("field").GetString());
    }

    [Fact]
    public async Task ListStream_WhenSelectingProperties_ShouldValidateAndLimitRowsWithoutDeduplicating()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(
                new ResourceQueryRow { Id = 1, Number = "A", Carrier = "other" },
                new ResourceQueryRow { Id = 2, Number = "B", Carrier = "shared" },
                new ResourceQueryRow { Id = 3, Number = "C", Carrier = "shared" });
            return await db.SaveChangesAsync(token);
        }, ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        const string route = "/model-query-crud/model-query-fixture/list-stream";

        using var full = await client.PostAsJsonAsync(route, new { MaxResultCount = 2, Page = 2, DisablePage = true }, ct);
        full.EnsureSuccessStatusCode();
        using var fullJson = JsonDocument.Parse(await full.Content.ReadAsStringAsync(ct));
        Assert.Equal(new[] { "C", "B" }, fullJson.RootElement.EnumerateArray().Select(item => item.GetProperty("number").GetString()));
        Assert.Equal(new[] { 3, 2 }, fullJson.RootElement.EnumerateArray().Select(item => item.GetProperty("id").GetInt32()));

        using var selected = await client.PostAsJsonAsync(route, new
        {
            IncludeFields = new[] { "Carrier" }, Features = "Distinct", MaxResultCount = 2, Page = 2
        }, ct);
        selected.EnsureSuccessStatusCode();
        using var selectedJson = JsonDocument.Parse(await selected.Content.ReadAsStringAsync(ct));
        Assert.Equal(new[] { "shared", "shared" }, selectedJson.RootElement.EnumerateArray()
            .Select(item => Assert.Single(item.EnumerateObject()).Value.GetString()));

        using var invalid = await client.PostAsJsonAsync(route, new { IncludeFields = new[] { "unknown" } }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("unknown", await invalid.Content.ReadAsStringAsync(ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListStream_WhenRequestIsAborted_ShouldCancelDatabaseEnumeration(bool selectFields)
    {
        var ct = TestContext.Current.CancellationToken;
        var observer = new BlockReadUntilCancelled();
        await using var host = await new ResourceQueryFactory(observer).CreateAsync(cancellationToken: ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        observer.Enabled = true;
        var request = client.PostAsJsonAsync("/model-query-crud/model-query-fixture/list-stream",
            new { IncludeFields = selectFields ? new[] { "code" } : Array.Empty<string>() }, cancellation.Token);
        try
        {
            var databaseToken = await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            await observer.Exited.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(databaseToken.IsCancellationRequested);
        }
        finally
        {
            observer.Release.TrySetResult();
            await cancellation.CancelAsync();
        }
    }

    [Fact]
    public async Task Operations_WhenPublishingResourceQueries_ShouldRetainRoutesAndDescribeCollections()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory(payloadName: "payload").CreateAsync(cancellationToken: ct);
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var routes = endpoints.Select(endpoint => endpoint.Metadata.GetMetadata<ApplicationOperationEndpointMetadata>())
            .OfType<ApplicationOperationEndpointMetadata>()
            .Where(metadata => metadata.Operation.Binding?.ImplementationType == typeof(ResourceCatalogFixture))
            .Select(metadata => (metadata.Operation.MethodName, metadata.Binding.Method, metadata.Binding.Route.TrimStart('/')))
            .OrderBy(route => route.MethodName)
            .ToArray();
        Assert.Equal(new[]
        {
            ("BulkDeleteAsync", "POST", "api/catalog-fixture/bulk-delete"),
            ("CreateAsync", "POST", "api/catalog-fixture"),
            ("DeleteAsync", "DELETE", "api/catalog-fixture/{id}"),
            ("GetAlternateAsync", "GET", "api/catalog-fixture/alternate"),
            ("GetAsync", "GET", "api/catalog-fixture/{id}"),
            ("GetListAsync", "GET", "api/catalog-fixture"),
            ("ListAsync", "POST", "api/catalog-fixture/list"),
            ("ListStreamAsync", "POST", "api/catalog-fixture/list-stream"),
            ("UpdateAsync", "PUT", "api/catalog-fixture/{id}")
        }, routes);

        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync($"role.{ResourceQueryFixtureManifest.RoleId}", ct);
        var streamSchema = document.Paths["/api/catalog-fixture/list-stream"].Operations![HttpMethod.Post]
            .Responses!["200"].Content!["application/json"].Schema!;
        AssertRowAlternatives(streamSchema.Items!, typeof(ResourceQueryDto));
        var pageSchema = document.Paths["/api/catalog-fixture"].Operations![HttpMethod.Get]
            .Responses!["200"].Content!["application/json"].Schema!;
        AssertRowAlternatives(pageSchema.Properties!["payload"].Properties!["items"].Items!, typeof(ResourceQueryDto));
        var envelope = Assert.IsType<OpenApiSchemaReference>(Assert.Single(pageSchema.AllOf!));
        var baseEnvelope = document.Components!.Schemas![envelope.Reference.Id!];
        Assert.Contains("status", baseEnvelope.Properties!.Keys);
        var originalPayload = baseEnvelope.Properties["payload"];
        Assert.Contains(originalPayload.OneOf!, item => item.Type == JsonSchemaType.Null);
        var originalPage = Assert.Single(originalPayload.OneOf!.OfType<OpenApiSchemaReference>());
        Assert.Contains("totalCount", document.Components.Schemas[originalPage.Reference.Id!].Properties!.Keys);
        Assert.Equal(JsonSchemaType.Object | JsonSchemaType.Null, pageSchema.Properties!["payload"].Type);
        var alternateSchema = document.Paths["/api/catalog-fixture/alternate"].Operations![HttpMethod.Get]
            .Responses!["200"].Content!["application/json"].Schema!;
        AssertRowAlternatives(alternateSchema.Properties!["payload"].Properties!["items"].Items!, typeof(CatalogExportRow));

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.GetAsync($"/swagger/role.{ResourceQueryFixtureManifest.RoleId}/swagger.json", ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var paths = json.RootElement.GetProperty("paths");
        static JsonElement ResponseSchema(JsonElement path, string method) =>
            path.GetProperty(method).GetProperty("responses").GetProperty("200").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema");
        var streamJson = ResponseSchema(paths.GetProperty("/api/catalog-fixture/list-stream"), "post");
        AssertJsonAlternatives(streamJson.GetProperty("items"), typeof(ResourceQueryDto));
        var pageJson = ResponseSchema(paths.GetProperty("/api/catalog-fixture"), "get");
        AssertJsonAlternatives(pageJson.GetProperty("properties").GetProperty("payload").GetProperty("properties")
            .GetProperty("items").GetProperty("items"), typeof(ResourceQueryDto));
        Assert.True(pageJson.GetProperty("properties").GetProperty("payload").GetProperty("nullable").GetBoolean());
        var schemaJson = json.RootElement.GetProperty("components").GetProperty("schemas");
        var envelopeJson = schemaJson.GetProperty(envelope.Reference.Id!).GetProperty("properties");
        Assert.True(envelopeJson.TryGetProperty("status", out _));
        Assert.True(envelopeJson.GetProperty("payload").GetProperty("nullable").GetBoolean());
        Assert.True(schemaJson.GetProperty(originalPage.Reference.Id!).GetProperty("properties").TryGetProperty("totalCount", out _));

        static void AssertJsonAlternatives(JsonElement schema, Type rowType)
        {
            Assert.Collection(schema.GetProperty("anyOf").EnumerateArray().ToArray(),
                row => Assert.EndsWith(rowType.Name, row.GetProperty("$ref").GetString()),
                selection => Assert.Equal("object", selection.GetProperty("type").GetString()));
        }

        static void AssertRowAlternatives(IOpenApiSchema schema, Type rowType)
        {
            Assert.Collection(schema.AnyOf!, row =>
            {
                var reference = Assert.IsType<OpenApiSchemaReference>(row);
                Assert.EndsWith(rowType.Name, reference.Reference.Id);
            }, selected => Assert.Equal(JsonSchemaType.Object, selected.Type));
        }
    }

    [Fact]
    public async Task ReadPage_WhenProjectingAlternateRows_ShouldKeepHeaderSelectionAndPaging()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        await host.SeedAsync<ResourceQueryContext, int>(async (db, token) =>
        {
            db.Rows.AddRange(new ResourceQueryRow { Id = 10, Number = "A" }, new ResourceQueryRow { Id = 20, Number = "B" });
            return await db.SaveChangesAsync(token);
        }, ct);
        await using var scope = host.CreateScope(ct);
        var input = new CrudPageRequestDto { IncludeFields = ["code"], MaxResultCount = 1, Page = 2 };
        var repository = scope.Resolve<ResourceQueryRepository>();
        var page = await scope.Resolve<IResourceQueryExecutor<ResourceQueryRow>>().From(
            repository.Query, input, window => window.Select(row => new CatalogExportRow(row.Number))).PageAsync(ct);

        Assert.Equal("A", Assert.Single(page.Items).Number);
        Assert.Equal("code", Assert.Single(input.IncludeFields));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.CurrentPage);
        Assert.Equal(1, page.PageSize);
        Assert.Null(page.Cursor);

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var full = await client.GetAsync("/api/catalog-fixture/alternate?MaxResultCount=1", ct);
        full.EnsureSuccessStatusCode();
        using var fullJson = JsonDocument.Parse(await full.Content.ReadAsStringAsync(ct));
        var fullItem = Assert.Single(fullJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("number", Assert.Single(fullItem.EnumerateObject()).Name);
        Assert.Equal("B", fullItem.GetProperty("number").GetString());

        using var selected = await client.GetAsync("/api/catalog-fixture/alternate?IncludeFields=Region&MaxResultCount=1", ct);
        selected.EnsureSuccessStatusCode();
        using var selectedJson = JsonDocument.Parse(await selected.Content.ReadAsStringAsync(ct));
        var selectedItem = Assert.Single(selectedJson.RootElement.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("region", Assert.Single(selectedItem.EnumerateObject()).Name);
    }

    [Fact]
    public async Task CrudWrites_WhenUpdatingDeletingAndRollingBack_ShouldUseTheOwningTransaction()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await new ResourceQueryFactory().CreateAsync(cancellationToken: ct);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

        using var failedCreate = await client.PostAsJsonAsync("/api/catalog-fixture", new CatalogCreateInput("rollback", "north", "carrier", true), ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failedCreate.StatusCode);
        await host.VerifyAsync<ResourceQueryContext>(async (db, token) => Assert.Empty(await db.Rows.ToListAsync(token)), ct);

        using var created = await client.PostAsJsonAsync("/api/catalog-fixture", new CatalogCreateInput("A", "north", "carrier"), ct);
        created.EnsureSuccessStatusCode();
        var id = 0;
        await host.VerifyAsync<ResourceQueryContext>(async (db, token) => id = (await db.Rows.SingleAsync(token)).Id, ct);
        Assert.True(id > 0);
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        Assert.Equal($"Created successfully: {id}", createdJson.RootElement.GetProperty("message").GetString());

        using var changed = await client.PutAsJsonAsync($"/api/catalog-fixture/{id}", new CatalogUpdateInput("B"), ct);
        changed.EnsureSuccessStatusCode();
        using var fetched = await client.GetAsync($"/api/catalog-fixture/{id}", ct);
        fetched.EnsureSuccessStatusCode();
        using var fetchedJson = JsonDocument.Parse(await fetched.Content.ReadAsStringAsync(ct));
        var detail = fetchedJson.RootElement.GetProperty("data");
        Assert.Equal("B", detail.GetProperty("number").GetString());
        Assert.Equal("north", detail.GetProperty("region").GetString());
        Assert.Equal("carrier", detail.GetProperty("carrier").GetString());

        using var bulkDeleted = await client.PostAsJsonAsync("/api/catalog-fixture/bulk-delete", new { Ids = new[] { id } }, ct);
        bulkDeleted.EnsureSuccessStatusCode();
        using var deletedMissing = await client.DeleteAsync($"/api/catalog-fixture/{id}", ct);
        deletedMissing.EnsureSuccessStatusCode();
        using var deletedJson = JsonDocument.Parse(await deletedMissing.Content.ReadAsStringAsync(ct));
        Assert.Equal($"Deleted successfully: {id}", deletedJson.RootElement.GetProperty("message").GetString());
        using var hidden = await client.GetAsync($"/api/catalog-fixture/{id}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, hidden.StatusCode);
        using var hiddenJson = JsonDocument.Parse(await hidden.Content.ReadAsStringAsync(ct));
        Assert.Equal("The requested data was not found.", hiddenJson.RootElement.GetProperty("message").GetString());
        await host.VerifyAsync<ResourceQueryContext>(async (db, token) =>
            Assert.True((await db.Rows.IgnoreQueryFilters().SingleAsync(token)).IsDeleted), ct);
    }

    private sealed class ResourceQueryFactory(DbCommandInterceptor? interceptor = null, string? payloadName = null)
        : MonicaTestApplicationFactory<ResourceQueryIntegrationTests>
    {
        protected override IEnumerable<System.Reflection.Assembly> TypeDiscoveryAssemblies =>
            [typeof(DomainDeclaration).Assembly, typeof(ResourceQueryFixtureManifest).Assembly];


        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddDependencyInjection();
            builder.AddResultEnvelope(options => options.FieldNames.Data = payloadName);
            builder.ConfigureApplication(options => options.AppId = "resource-test");
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = typeof(ResourceQueryFixtureManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["resource-test"] = new() { Roles = [ResourceQueryFixtureManifest.RoleId] }
                };
            });
            builder.AddApplicationEndpoints();
            builder.AddAuthorization(a => a.For(SwaggerPermissions.View).AllowAnonymous());
            builder.AddSwagger();
            builder.AddRepository().AddResourceQueries().AddRepositoryDbContext<ResourceQueryContext>(
                (_, options) => options.UseSqlite("Data Source=unused"));
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.UseTestDatabase<ResourceQueryContext>((_, options) =>
            {
                if (interceptor is not null) options.AddInterceptors(interceptor);
            });
            services.AddScoped<ResourceQueryRepository>();
            services.AddScoped<UuidCursorRepository>();
        }
    }
}
