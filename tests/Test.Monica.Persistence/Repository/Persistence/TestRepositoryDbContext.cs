using Microsoft.EntityFrameworkCore;
using Monica.Repository.Entity.Abstractions.Auditing;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Services;
using System.ComponentModel.DataAnnotations.Schema;

namespace Test.Monica.Repository.Persistence;

/// <summary>
/// Fully audited soft-delete entity used by repository concept tests.
/// </summary>
public sealed class SoftDeleteAuditRow : FullAuditedEntity<Guid>, IHasConcurrencyStamp
{
    public SoftDeleteAuditRow() => Id = Guid.CreateVersion7();
    public string Title { get; set; } = string.Empty;
    public string ConcurrencyStamp { get; set; } = string.Empty;
    public int TenantId { get; set; } = 1;
    public RowDetail? Detail { get; set; }
}

/// <summary>
/// Entity without the soft-delete contract, used to verify hard deletes keep hard semantics.
/// </summary>
public sealed class HardDeleteRow : Entity<Guid>, IHasCreationTime, IAuditedEntity
{
    public HardDeleteRow() => Id = Guid.CreateVersion7();
    public string Title { get; set; } = string.Empty;

    public DateTime CreationTime { get; private set; }
    public DateTime? EditedAt { get; private set; }

    [NotMapped] public Action<PersistenceChangeKind>? OnAudit { get; set; }

    public void ApplyAudit(PersistenceChangeKind kind, in AuditStamp stamp)
    {
        OnAudit?.Invoke(kind);
        if (kind == PersistenceChangeKind.Created) CreationTime = stamp.Time;
        else EditedAt = stamp.Time;
    }

    public List<RequiredChildRow> Children { get; set; } = [];
}

/// <summary>
/// Required dependent used to observe EF's orphan-deletion timing.
/// </summary>
public sealed class RequiredChildRow : Entity<Guid>
{
    public RequiredChildRow() => Id = Guid.CreateVersion7();
    public Guid ParentId { get; set; }
}

/// <summary>
/// Repository DbContext hosting the concept-test entities.
/// </summary>
public sealed class TestRepositoryDbContext(
    DbContextOptions<TestRepositoryDbContext> options,
    IServiceProvider serviceProvider)
    : RepositoryDbContext<TestRepositoryDbContext>(options, serviceProvider)
{
    public DbSet<SoftDeleteAuditRow> SoftDeleteRows => Set<SoftDeleteAuditRow>();

    public DbSet<PropertyBagRow> PropertyBags => Set<PropertyBagRow>();
    public DbSet<HardDeleteRow> HardDeleteRows => Set<HardDeleteRow>();
    public DbSet<GeneratedKeyRow> GeneratedRows => Set<GeneratedKeyRow>();
    public DbSet<ApplicationUuidRow> UuidRows => Set<ApplicationUuidRow>();

    protected override void OnModelCreatingExtend(ModelBuilder builder)
    {
        var requests = builder.Entity<RequestRow>();
        requests.Property(row => row.Source).HasDefaultValue("api");
        base.OnModelCreatingExtend(builder);
        requests.HasKey(row => new { row.Warehouse, row.Number });
        requests.HasIndex(row => new { row.Warehouse, row.RequestId }).IsUnique();
        builder.Entity<SoftDeleteAuditRow>().Property(row => row.Id).ValueGeneratedNever();
        builder.Entity<HardDeleteRow>().Property(row => row.Id).ValueGeneratedNever();
        builder.Entity<RequiredChildRow>().Property(row => row.Id).ValueGeneratedNever();
        builder.Entity<SoftDeleteAuditRow>().HasQueryFilter("Tenant", row => row.TenantId == 1);
        builder.Entity<SoftDeleteAuditRow>().OwnsOne(row => row.Detail);
        builder.Entity<HardDeleteRow>().HasMany(row => row.Children).WithOne()
            .HasForeignKey(row => row.ParentId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Tests optional request keys and an application-owned store default.</summary>
public sealed class RequestRow
{
    public required string Warehouse { get; set; }
    public int Number { get; set; }
    public string? RequestId { get; set; }
    public string? Source { get; set; }
}

public sealed class RowDetail
{
    public string Value { get; set; } = string.Empty;
}

public sealed class GeneratedKeyRow : Entity<int>
{
    public string Title { get; set; } = string.Empty;
}

/// <summary>An application-owned UUID identity used by tracked and native persistence scenarios.</summary>
public sealed class ApplicationUuidRow : Entity<Guid>
{
    public string Title { get; set; } = string.Empty;
}

/// <summary>Composite-key row for repository registration and JSON persistence tests.</summary>
[PrimaryKey(nameof(Area), nameof(Number))]
public sealed class PropertyBagRow : Entity, IHasExtraProperties
{
    public int Area { get; set; }
    public long Number { get; set; }
    public ExtraPropertyDictionary ExtraProperties { get; set; } = [];
    public override object?[] GetKeys() => [Area, Number];
}

/// <summary>Moves forward on each read to distinguish a shared batch timestamp from per-row timestamps.</summary>
internal sealed class AdvancingAuditClock : TimeProvider
{
    private int _seconds;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(++_seconds);
}
