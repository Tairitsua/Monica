using Microsoft.EntityFrameworkCore;
using Monica.EntityFrameworkCore.Extensions;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Configuration.EfCore.Entities;
using Monica.Configuration.Models;
using Monica.Repository.Persistence.Services;

namespace Monica.Configuration.EfCore.DbContext;

/// <summary>EF Core context containing the eight configuration persistence tables.</summary>
/// <remarks>The consuming host owns schema creation and migrations.</remarks>
public sealed class ConfigurationDbContext(DbContextOptions<ConfigurationDbContext> options, ICachedServiceProvider serviceProvider)
    : RepositoryDbContext<ConfigurationDbContext>(options, serviceProvider)
{
    public DbSet<ConfigurationDefinitionEntity> ConfigurationDefinitions => Set<ConfigurationDefinitionEntity>();
    public DbSet<ConfigurationDefinitionPublishHistoryEntity> ConfigurationDefinitionPublishHistories => Set<ConfigurationDefinitionPublishHistoryEntity>();
    public DbSet<ConfigurationDefinitionPublisherStateEntity> ConfigurationDefinitionPublishers => Set<ConfigurationDefinitionPublisherStateEntity>();
    public DbSet<ConfigurationEffectiveValueEntity> ConfigurationEffectiveValues => Set<ConfigurationEffectiveValueEntity>();
    public DbSet<ConfigurationValueHistoryEntity> ConfigurationValueHistories => Set<ConfigurationValueHistoryEntity>();
    public DbSet<ConfigurationMutationGroupEntity> ConfigurationMutationGroups => Set<ConfigurationMutationGroupEntity>();
    public DbSet<ConfigurationUnifiedVersionEntity> ConfigurationUnifiedVersions => Set<ConfigurationUnifiedVersionEntity>();
    public DbSet<ConfigurationUnifiedVersionDocumentEntity> ConfigurationUnifiedVersionDocuments => Set<ConfigurationUnifiedVersionDocumentEntity>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => ConfigureRepositoryModel(optionsBuilder);

    protected override void OnModelCreatingExtend(ModelBuilder modelBuilder)
    {
        var definitions = modelBuilder.Entity<ConfigurationDefinitionEntity>();
        var publishers = modelBuilder.Entity<ConfigurationDefinitionPublisherStateEntity>();
        var publicationHistory = modelBuilder.Entity<ConfigurationDefinitionPublishHistoryEntity>();
        var values = modelBuilder.Entity<ConfigurationEffectiveValueEntity>();
        var history = modelBuilder.Entity<ConfigurationValueHistoryEntity>();
        var groups = modelBuilder.Entity<ConfigurationMutationGroupEntity>();
        var versions = modelBuilder.Entity<ConfigurationUnifiedVersionEntity>();
        var documents = modelBuilder.Entity<ConfigurationUnifiedVersionDocumentEntity>();

        definitions.HasKey(entity => entity.DefinitionKey);
        publishers.HasKey(entity => new { entity.DefinitionKey, entity.PublisherKey });
        publicationHistory.HasKey(entity => entity.HistoryId);
        values.HasKey(entity => entity.DefinitionKey);
        history.HasKey(entity => entity.HistoryId);
        groups.HasKey(entity => entity.GroupId);
        versions.HasKey(entity => entity.Version);
        documents.HasKey(entity => new { entity.Version, entity.DefinitionKey });
        base.OnModelCreatingExtend(modelBuilder);

        definitions.ToMonicaInfrastructureTable("ConfigurationDefinitions");
        publishers.ToMonicaInfrastructureTable("ConfigurationDefinitionPublishers");
        publicationHistory.ToMonicaInfrastructureTable("ConfigurationDefinitionPublishHistories");
        values.ToMonicaInfrastructureTable("ConfigurationEffectiveValues");
        groups.ToMonicaInfrastructureTable("ConfigurationMutationGroups");
        history.ToMonicaInfrastructureTable("ConfigurationValueHistories");
        versions.ToMonicaInfrastructureTable("ConfigurationUnifiedVersions");
        documents.ToMonicaInfrastructureTable("ConfigurationUnifiedVersionDocuments");

        foreach (var entity in new[] { definitions.Metadata, publishers.Metadata, publicationHistory.Metadata,
                     values.Metadata, history.Metadata, documents.Metadata })
            modelBuilder.Entity(entity.ClrType).Property<string>("DefinitionKey")
                .HasMaxLength(ConfigurationDefinitionKey.MaxLength);

        definitions.Property(entity => entity.DefinitionRevision).IsConcurrencyToken();
        definitions.Property(entity => entity.FromProject).HasMaxLength(200);
        definitions.Property(entity => entity.Category).HasMaxLength(200);
        definitions.HasIndex(entity => entity.FromProject);
        definitions.HasIndex(entity => entity.Category);
        publishers.Property(entity => entity.PublisherKey).HasMaxLength(191);
        publishers.Property(entity => entity.ObservationKind).HasMaxLength(50);
        publishers.Property(entity => entity.ReloadBehavior).HasMaxLength(50);
        publishers.HasIndex(entity => entity.PublisherKey);
        publicationHistory.HasIndex(entity => new { entity.DefinitionKey, entity.DefinitionRevision }).IsUnique();
        publicationHistory.Property(entity => entity.FromProject).HasMaxLength(200);
        publicationHistory.Property(entity => entity.Category).HasMaxLength(200);
        values.Property(entity => entity.Version).IsConcurrencyToken();
        history.HasIndex(entity => new { entity.DefinitionKey, entity.ModifiedTime });
        history.HasIndex(entity => entity.MutationGroupId);
        groups.HasIndex(entity => entity.CreatedTime);
        versions.Property(entity => entity.Version).ValueGeneratedOnAdd();
        versions.HasIndex(entity => entity.CreatedTime);
        versions.HasIndex(entity => entity.MutationGroupId);
        documents.HasIndex(entity => new { entity.DefinitionKey, entity.Version });

        var provider = Database.ProviderName;
        var timeType = provider is not null && (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
            || provider.Contains("GaussDB", StringComparison.OrdinalIgnoreCase)) ? "timestamp with time zone" : "timestamp";
        publicationHistory.Property(entity => entity.PublishedTime).HasPrecision(6).HasColumnType(timeType);
        values.Property(entity => entity.LastModifiedTime).HasPrecision(6).HasColumnType(timeType);
        history.Property(entity => entity.ModifiedTime).HasPrecision(6).HasColumnType(timeType);
        groups.Property(entity => entity.CreatedTime).HasPrecision(6).HasColumnType(timeType);
        groups.Property(entity => entity.RolledBackTime).HasPrecision(6).HasColumnType(timeType);
        versions.Property(entity => entity.CreatedTime).HasPrecision(6).HasColumnType(timeType);

        // Repository defaults must not collapse absent JSON documents or optional audit fields into empty strings.
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        foreach (var property in entity.GetProperties().Where(property => property.ClrType == typeof(string) && property.IsNullable))
        {
            property.SetDefaultValue(null);
            modelBuilder.Entity(entity.ClrType).Property(property.Name).ValueGeneratedNever();
        }
    }
}
