using Microsoft.EntityFrameworkCore;
using Monica.EntityFrameworkCore.Extensions;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.Models;
using Monica.Repository.Persistence.Services;

namespace Monica.Configuration.EfCore.DbContext;

/// <summary>EF Core context containing the five configuration persistence tables.</summary>
/// <remarks>The consuming host owns schema creation and migrations.</remarks>
public sealed class ConfigurationDbContext(DbContextOptions<ConfigurationDbContext> options, IServiceProvider serviceProvider)
    : RepositoryDbContext<ConfigurationDbContext>(options, serviceProvider)
{
    public DbSet<ConfigurationEffectiveValueEntity> ConfigurationEffectiveValues => Set<ConfigurationEffectiveValueEntity>();
    public DbSet<ConfigurationValueHistoryEntity> ConfigurationValueHistories => Set<ConfigurationValueHistoryEntity>();
    public DbSet<ConfigurationMutationGroupEntity> ConfigurationMutationGroups => Set<ConfigurationMutationGroupEntity>();
    public DbSet<ConfigurationSnapshotEntity> ConfigurationSnapshots => Set<ConfigurationSnapshotEntity>();
    public DbSet<ConfigurationSnapshotDocumentEntity> ConfigurationSnapshotDocuments => Set<ConfigurationSnapshotDocumentEntity>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => ConfigureRepositoryModel(optionsBuilder);

    protected override void OnModelCreatingExtend(ModelBuilder modelBuilder)
    {
        var values = modelBuilder.Entity<ConfigurationEffectiveValueEntity>();
        var history = modelBuilder.Entity<ConfigurationValueHistoryEntity>();
        var groups = modelBuilder.Entity<ConfigurationMutationGroupEntity>();
        var snapshots = modelBuilder.Entity<ConfigurationSnapshotEntity>();
        var documents = modelBuilder.Entity<ConfigurationSnapshotDocumentEntity>();

        values.HasKey(entity => entity.DefinitionKey);
        history.HasKey(entity => entity.HistoryId);
        groups.HasKey(entity => entity.GroupId);
        snapshots.HasKey(entity => entity.Version);
        documents.HasKey(entity => new { entity.Version, entity.DefinitionKey });
        base.OnModelCreatingExtend(modelBuilder);

        values.ToMonicaInfrastructureTable("ConfigurationEffectiveValues");
        groups.ToMonicaInfrastructureTable("ConfigurationMutationGroups");
        history.ToMonicaInfrastructureTable("ConfigurationValueHistories");
        snapshots.ToMonicaInfrastructureTable("ConfigurationSnapshots");
        documents.ToMonicaInfrastructureTable("ConfigurationSnapshotDocuments");

        foreach (var entity in new[] { values.Metadata, history.Metadata, documents.Metadata })
            modelBuilder.Entity(entity.ClrType).Property<string>("DefinitionKey")
                .HasMaxLength(ConfigurationDefinitionKey.MaxLength);

        values.Property(entity => entity.Version).IsConcurrencyToken();
        history.HasIndex(entity => new { entity.DefinitionKey, entity.ModifiedTime });
        history.HasOne<ConfigurationMutationGroupEntity>().WithMany().HasForeignKey(row => row.MutationGroupId)
            .OnDelete(DeleteBehavior.Restrict);
        groups.HasIndex(entity => entity.CreatedTime);
        snapshots.Property(entity => entity.Version).ValueGeneratedOnAdd();
        snapshots.HasIndex(entity => entity.CreatedTime);
        snapshots.HasIndex(entity => entity.MutationGroupId);
        documents.HasIndex(entity => new { entity.DefinitionKey, entity.Version });

        var provider = Database.ProviderName;
        var timeType = provider is not null && (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || provider.Contains("GaussDB", StringComparison.OrdinalIgnoreCase)) ? "timestamp with time zone" : "timestamp";
        values.Property(entity => entity.LastModifiedTime).HasPrecision(6).HasColumnType(timeType);
        history.Property(entity => entity.ModifiedTime).HasPrecision(6).HasColumnType(timeType);
        groups.Property(entity => entity.CreatedTime).HasPrecision(6).HasColumnType(timeType);
        snapshots.Property(entity => entity.CreatedTime).HasPrecision(6).HasColumnType(timeType);

        // Only required, non-key strings in the configuration schema have an empty store default.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredProperties()))
        {
            if (property.ClrType == typeof(string) && !property.IsNullable && !property.IsKey())
                property.SetDefaultValue(string.Empty);
        }
    }
}
