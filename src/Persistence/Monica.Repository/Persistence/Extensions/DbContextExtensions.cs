using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Services.Support;

namespace Monica.Repository.Persistence.Extensions;

/// <summary>EF model and query conventions used by Monica repositories.</summary>
public static class DbContextExtensions
{
    /// <summary>Maps the concurrency token and JSON property bag for entities that declare those contracts.</summary>
    public static void UnifiedConfigEntity(this EntityTypeBuilder builder)
    {
        var type = builder.Metadata.ClrType;
        if (typeof(IHasConcurrencyStamp).IsAssignableFrom(type))
        {
            const string stamp = nameof(IHasConcurrencyStamp.ConcurrencyStamp);
            builder.Property<string>(stamp).HasColumnName(stamp)
                .HasMaxLength(ModuleRepositoryOption.ConcurrencyStampMaxLength).IsConcurrencyToken();
        }

        if (typeof(IHasExtraProperties).IsAssignableFrom(type))
        {
            const string bag = nameof(IHasExtraProperties.ExtraProperties);
            builder.Property<ExtraPropertyDictionary>(bag).HasColumnName(bag)
                .HasConversion(new ExtraPropertiesValueConverter(), new ExtraPropertyDictionaryValueComparer());
        }
    }

    /// <summary>Recognizes explicit query ordering before a caller appends secondary ordering.</summary>
    public static bool HasBeenOrdered<TEntity>(this IQueryable<TEntity> query,
        [NotNullWhen(true)] out IOrderedQueryable<TEntity>? orderedQueryable)
    {
        orderedQueryable = query.Expression.Type == typeof(IOrderedQueryable<TEntity>)
            ? query as IOrderedQueryable<TEntity>
            : null;
        return orderedQueryable is not null;
    }
}
