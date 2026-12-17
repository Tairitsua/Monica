using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity.Abstractions;
using Monica.ModelQuery.Abstractions;
using Monica.Repository.Queries.Abstractions;
using Monica.Repository.Queries.Services;

namespace Monica.Modules;

/// <summary>Composes repository-backed page and stream execution with ModelQuery.</summary>
public static class ModuleRepositoryResourceQueryExtensions
{
    extension(ModuleRegistration<ModuleRepository, ModuleRepositoryOption> registration)
    {
        /// <summary>
        /// Enables the scoped resource query executor and EF Core translation of ModelQuery LIKE and search.
        /// Includes ModelQuery registration when needed. Configure the EF stores separately.
        /// </summary>
        public ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddResourceQueries()
            => registration.Require<ModuleModelQuery>().ConfigureServices(context =>
            {
                var services = context.Services;
                services.TryAddScoped(typeof(ResourceQueryOrdering<>));
                services.TryAddScoped(typeof(IResourceQueryExecutor<>), typeof(ResourceQueryExecutor<>));
                services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<IModelQueryLikeExpressionTranslator, EntityFrameworkCoreLikeExpressionTranslator>());
            });
    }
}
