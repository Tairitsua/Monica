using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.WebApi.ModelQuery.Abstractions;
using Monica.WebApi.ModelQuery.Exceptions;
using NSubstitute;
using Xunit;

namespace Test.Monica.WebApi.ModelQuery.Providers;

public sealed class ModelQueryLikeTranslationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InMemoryAndUnknownProvidersNeverUseTheEfTranslator(bool enableEf)
    {
        await using var host = await new Factory(enableEf).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var query = host.Services.GetRequiredService<IModelQuery<Row>>();
        List<Row> rows = [new() { Name = "Alpha" }, new() { Name = "Beta" }];
        var local = rows.AsQueryable();
        var remote = Substitute.For<IQueryable<Row>>();
        var provider = Substitute.For<IQueryProvider>();
        remote.Provider.Returns(provider);

        Assert.Same(rows[0], Assert.Single(query.ApplySearch(rows, "Alp", [nameof(Row.Name)])));
        foreach (var compose in Operations(query))
        {
            Assert.Same(rows[0], Assert.Single(compose(local)));
            Assert.Throws<ModelQueryExpressionGenerationException>(() => compose(remote));
        }
        remote.DidNotReceive().GetEnumerator();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EfTranslationIsOptInAndDoesNotRequireControllersOrRepositories(bool enableEf)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new Factory(enableEf).CreateAsync(cancellationToken: token);
        Assert.False(host.Application.Modules.IsRegistered(typeof(ModuleWebApiCrud)));
        Assert.False(host.Application.Modules.IsRegistered(typeof(ModuleAutoControllers)));
        Assert.False(host.Application.Modules.IsRegistered(typeof(ModuleRepository)));
        var query = host.Services.GetRequiredService<IModelQuery<Row>>();
        await using var database = new QueryContext(new DbContextOptionsBuilder<QueryContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await database.Database.OpenConnectionAsync(token);
        await database.Database.EnsureCreatedAsync(token);
        database.AddRange(new Row { Name = "Alpha" }, new Row { Name = "Beta" });
        await database.SaveChangesAsync(token);
        foreach (var compose in Operations(query))
        {
            if (!enableEf)
            {
                Assert.Throws<ModelQueryExpressionGenerationException>(() => compose(database.Rows));
                continue;
            }
            var filtered = compose(database.Rows);
            Assert.Contains(" LIKE ", filtered.ToQueryString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Alpha", (await filtered.SingleAsync(token)).Name);
        }
    }

    private static Func<IQueryable<Row>, IQueryable<Row>>[] Operations(IModelQuery<Row> query) =>
    [
        source => query.ApplyFilter(source, "Name like \"Alp%\""),
        source => query.ApplyFilter(source, "Name explike \"Alp|Other\""),
        source => query.ApplySearch(source, "Alp", [nameof(Row.Name)])
    ];

    private sealed class Factory(bool enableEf) : MonicaTestApplicationFactory<ModuleModelQuery>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            var modelQuery = builder.AddModelQuery();
            if (enableEf) modelQuery.UseEntityFrameworkCore();
        }
    }

    private sealed class QueryContext(DbContextOptions<QueryContext> options) : DbContext(options)
    {
        public DbSet<Row> Rows => Set<Row>();
    }

    public sealed class Row
    {
        public int Id { get; set; }
        public required string Name { get; set; }
    }
}
