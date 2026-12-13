using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity.Abstractions;
using Monica.WebApi.Crud.ModelQuery;
using Monica.WebApi.ModelQuery.Abstractions;

namespace Monica.Modules;

/// <summary>Connects ModelQuery to Entity Framework Core without activating MVC or repositories.</summary>
public static class ModuleModelQueryEntityFrameworkCoreExtensions
{
    extension(ModuleRegistration<ModuleModelQuery, ModuleModelQueryOption> registration)
    {
        /// <summary>Translates LIKE, ExpLike and search expressions for EF Core providers. AddWebApiCrud includes this registration.</summary>
        public ModuleRegistration<ModuleModelQuery, ModuleModelQueryOption> UseEntityFrameworkCore()
            => registration.ConfigureServices(context => context.Services.AddModelQueryEntityFrameworkCore());
    }

    internal static void AddModelQueryEntityFrameworkCore(this IServiceCollection services)
        => services.TryAddEnumerable(ServiceDescriptor.Singleton<IModelQueryLikeExpressionTranslator, EntityFrameworkCoreLikeExpressionTranslator>());
}
