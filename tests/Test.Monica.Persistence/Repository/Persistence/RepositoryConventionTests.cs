using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Entity.Abstractions.Auditing;
using Monica.Repository.Entity.Services;
using Monica.Repository.Entity.Utils;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Exceptions;
using Monica.Repository.Persistence.Extensions;
using Monica.Repository.Persistence.Services;
using Monica.Repository.Persistence.Services.Support;
using Monica.Testing.Doubles;
using Test.Monica.Repository.Hosting;
using Xunit;

namespace Test.Monica.Repository.Persistence;

public sealed class RepositoryConventionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RegisterSets_PreservesExplicitServicesAndExposesOnlyDeclaredAggregates()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRepository<SoftDeleteAuditRow>>(_ => throw new InvalidOperationException());
        var custom = services.Single();

        services.AddEntityRepositories<TestRepositoryDbContext>();
        services.AddEntityRepositories<TestRepositoryDbContext>();

        Assert.Same(custom, Assert.Single(services, d => d.ServiceType == custom.ServiceType));
        Check<IRepository<SoftDeleteAuditRow, Guid>, EfRepository<TestRepositoryDbContext, SoftDeleteAuditRow, Guid>>();
        Check<IEfEntityStore<SoftDeleteAuditRow, Guid>, EfRepository<TestRepositoryDbContext, SoftDeleteAuditRow, Guid>>();
        Check<IEfEntityStore<SoftDeleteAuditRow>, EfRepository<TestRepositoryDbContext, SoftDeleteAuditRow, Guid>>();
        Check<IEfEntityStore<PropertyBagRow>, EfRepository<TestRepositoryDbContext, PropertyBagRow>>();
        Check<IRepository<PropertyBagRow>, EfRepository<TestRepositoryDbContext, PropertyBagRow>>();
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IRepository<RequiredChildRow>));

        void Check<TService, TImplementation>() where TImplementation : TService
        {
            var descriptor = Assert.Single(services, d => d.ServiceType == typeof(TService));
            Assert.Equal(typeof(TImplementation), descriptor.ImplementationType);
            Assert.Equal(ServiceLifetime.Transient, descriptor.Lifetime);
        }
    }

    [Fact]
    public async Task Discover_WhenCustomRepositoryIsPresent_ShouldScopeSelfAndDomainContractAndKeepDefaultStore()
    {
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: Token);
        await using var first = app.CreateScope(Token);
        await using var second = app.CreateScope(Token);
        var concrete = first.Resolve<AuditRepository>();
        var contract = Assert.IsType<AuditRepository>(first.Resolve<IAuditRepository>());
        Assert.Same(concrete, first.Resolve<AuditRepository>());
        Assert.Same(contract, first.Resolve<IAuditRepository>());
        Assert.NotSame(contract, second.Resolve<IAuditRepository>());
        Assert.Same(concrete.Context, contract.Context);
        Assert.IsType<EfRepository<TestRepositoryDbContext, SoftDeleteAuditRow, Guid>>(first.Resolve<IRepository<SoftDeleteAuditRow, Guid>>());
    }

    private interface IAuditRepository : IRepository<SoftDeleteAuditRow, Guid>;

    private sealed class AuditRepository(TestRepositoryDbContext context)
        : EfRepository<TestRepositoryDbContext, SoftDeleteAuditRow, Guid>(context), IAuditRepository;

    [Fact]
    public void HasDefaultKeys_RequiresEveryComponentToBeUnassigned()
    {
        Assert.True(EntityHelper.HasDefaultKeys(new PropertyBagRow { Area = -1, Number = long.MinValue }));
        Assert.False(EntityHelper.HasDefaultKeys(new PropertyBagRow { Area = 1, Number = long.MinValue }));
        Assert.True(EntityHelper.HasDefaultKeys(new ApplicationUuidRow()));
        Assert.False(EntityHelper.HasDefaultKeys(new ApplicationUuidRow { Id = Guid.NewGuid() }));
    }

    [Fact]
    public void Setters_RespectPrivateAndReadOnlyPropertiesAndEvaluateFactoriesLazily()
    {
        IHasEntityVersion version = new PrivateRow();
        ObjectHelper.TrySetProperty(version, x => x.EntityVersion, () => 2);
        ObjectHelper.TrySetProperty(version, x => x.EntityVersion, x => x.EntityVersion + 1);
        Assert.Equal(3, version.EntityVersion);
        version = new ReadOnlyRow();
        ObjectHelper.TrySetProperty(version, x => x.EntityVersion, () => throw new InvalidOperationException());
        Assert.Equal(4, version.EntityVersion);
    }

    [Fact]
    public void Audit_PreservesImportedPairsAndRefreshesModificationIdentity()
    {
        var setter = new AuditPropertySetter(new TestCurrentUser("current", "Operator"),
            TimeProvider.System, Options.Create(new ModuleClockOption()));
        var imported = new DateTime(2021, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var row = new NamedRow
        {
            CreatorId = "source", Creator = "Author", CreationTime = imported,
            DeleterId = "source", Deleter = "Remover", DeletionTime = imported,
            LastModifierId = "earlier", LastModifier = "Editor"
        };

        setter.SetCreationProperties(row);
        setter.SetDeletionProperties(row);
        setter.SetModificationProperties(row);

        Assert.Equal(("source", "Author", imported), (row.CreatorId, row.Creator, row.CreationTime));
        Assert.Equal(("source", "Remover", (DateTime?)imported), (row.DeleterId, row.Deleter, row.DeletionTime));
        Assert.Equal(("current", "Operator"), (row.LastModifierId, row.LastModifier));
        Assert.NotNull(row.LastModificationTime);
    }

    [Fact]
    public async Task ExtraProperties_KeepStoredTypesAndTrackNestedChangesAcrossSaves()
    {
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: Token);
        var id = Guid.NewGuid();
        var timestamp = new DateTime(2025, 3, 4, 0, 0, 0, DateTimeKind.Utc);
        await app.ExecuteAsync(async scope =>
        {
            var db = scope.Resolve<TestRepositoryDbContext>();
            var values = new List<int> { 1 };
            var row = new PropertyBagRow { Area = 1, Number = 2 };
            row.SetProperty("time", timestamp).SetProperty("id", id).SetProperty("amount", 42)
                .SetProperty("empty", null).SetProperty("active", true).SetProperty("day", DayOfWeek.Monday)
                .SetProperty("data", values).SetProperty("nested", new { a = 1, b = "text" });
            scope.Resolve<IRepository<PropertyBagRow>>().Add(row);
            await db.SaveChangesAsync(Token);
            Assert.False(db.ChangeTracker.HasChanges());

            values.Add(2);
            Assert.True(db.ChangeTracker.HasChanges());
            await db.SaveChangesAsync(Token);
            db.ChangeTracker.Clear();
            var loaded = await db.PropertyBags.SingleAsync(Token);
            Assert.Equal(timestamp, loaded.GetProperty<DateTime?>("time"));
            Assert.Equal(id, loaded.GetProperty<Guid?>("id"));
            Assert.Equal(42L, Assert.IsType<long>(loaded.ExtraProperties["amount"]));
            Assert.Equal(42, loaded.GetProperty<int>("amount"));
            Assert.Equal(DayOfWeek.Monday, loaded.GetProperty<DayOfWeek>("day"));
            Assert.True(loaded.GetProperty<bool>("active"));
            Assert.Null(loaded.ExtraProperties["empty"]);
            Assert.Equal("fallback", loaded.GetProperty("empty", "fallback"));
            Assert.Equal(7, loaded.GetProperty("missing", 7));
            Assert.Equal([1, 2], Assert.IsType<int[]>(loaded.GetProperty<int[]>("data")));
            Assert.Equal("text", Assert.IsType<JsonElement>(loaded.ExtraProperties["nested"]).GetProperty("b").GetString());
            Assert.False(db.ChangeTracker.HasChanges());

            var amount = loaded.ExtraProperties["amount"];
            loaded.ExtraProperties.Remove("amount");
            loaded.SetProperty("amount", amount);
            Assert.False(db.ChangeTracker.HasChanges());
            loaded.SetProperty("amount", 43);
            await db.SaveChangesAsync(Token);
        }, cancellationToken: Token);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(43, (await db.PropertyBags.SingleAsync(ct)).GetProperty<int>("amount")), Token);
    }

    [Fact]
    public async Task RequiredLookup_ReportsTheRequestedEntityAndKey()
    {
        await using var app = await new RepositoryScenarioFactory(outbox: false).CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(async scope =>
        {
            var repository = scope.Resolve<IRepository<SoftDeleteAuditRow, Guid>>();
            var key = Guid.NewGuid();
            var error = await Assert.ThrowsAsync<EntityNotFoundException>(() => repository.GetAsync(key, Token));
            Assert.Equal(typeof(SoftDeleteAuditRow), error.EntityType);
            Assert.Equal(key, error.Id);
        }, cancellationToken: Token);
    }

    private class PrivateBase : IHasEntityVersion
    {
        public int EntityVersion { get; private set; }
    }

    private sealed class PrivateRow : PrivateBase;

    private sealed class ReadOnlyRow : IHasEntityVersion
    {
        public int EntityVersion => 4;
    }

    private sealed class NamedRow : FullAuditedEntity<Guid>, IHasCreatorName, IHasLastModifierName, IHasDeleterName
    {
        public string? Creator { get; set; }
        public string? LastModifier { get; set; }
        public string? Deleter { get; set; }
    }
}
