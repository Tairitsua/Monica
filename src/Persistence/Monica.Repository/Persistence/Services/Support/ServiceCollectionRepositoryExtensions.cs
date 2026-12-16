using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Abstractions;

namespace Monica.Repository.Persistence.Services.Support;

internal static class ServiceCollectionRepositoryExtensions
{
    // Register only the sets exposed by this context. The EF model can also contain owned and infrastructure rows.
    internal static void AddEntityRepositories<TContext>(this IServiceCollection services)
        where TContext : RepositoryDbContext<TContext>
    {
        foreach (var property in typeof(TContext).GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            var entity = FindSetElement(property.PropertyType);
            if (entity is null || !typeof(IEntity).IsAssignableFrom(entity)) continue;

            var keyed = entity.GetInterfaces().FirstOrDefault(contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEntity<>));
            var key = keyed?.GenericTypeArguments[0];
            var implementation = key is null
                ? typeof(EfRepository<,>).MakeGenericType(typeof(TContext), entity)
                : typeof(EfRepository<,,>).MakeGenericType(typeof(TContext), entity, key);

            services.TryAddTransient(typeof(IRepository<>).MakeGenericType(entity), implementation);
            services.TryAddTransient(typeof(IEfEntityStore<>).MakeGenericType(entity), implementation);
            if (key is null) continue;

            services.TryAddTransient(typeof(IRepository<,>).MakeGenericType(entity, key), implementation);
            services.TryAddTransient(typeof(IEfEntityStore<,>).MakeGenericType(entity, key), implementation);
        }
    }

    private static Type? FindSetElement(Type? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(DbSet<>))
                return type.GenericTypeArguments[0];
        }

        return null;
    }
}
