using Microsoft.Extensions.Options;
using Monica.ApplicationModel.ModelQuery.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.ModelQuery.Abstractions;
using Monica.ModelQuery.Providers;
using Monica.ModelQuery.Services;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleModelQueryBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers model query metadata, filtering, searching, and field projection services.
        /// </summary>
        public ModuleRegistration<ModuleModelQuery, ModuleModelQueryOption> AddModelQuery(
            Action<ModuleModelQueryOption>? action = null)
        {
            return builder.AddModule<ModuleModelQuery, ModuleModelQueryOption>(action);
        }
    }
}

/// <summary>
/// Registers host-owned model query snapshots and transient query services.
/// </summary>
public class ModuleModelQuery : MonicaModule<ModuleModelQueryOption>
{
    /// <inheritdoc />
    public override void ValidateOptions(ModuleModelQueryOption options, string? profileName)
    {
        var pagination = options.Pagination;
        if (pagination.DefaultResultCount <= 0 || pagination.MaximumResultCount < pagination.DefaultResultCount
            || pagination.MaximumCrudResultCount < pagination.DefaultResultCount)
            throw new OptionsValidationException(nameof(options.Pagination), typeof(ModelQueryPaginationOptions),
                ["The default result count must be positive and no higher than either maximum."]);
    }

    public override void ConfigureServices(ModuleContext<ModuleModelQueryOption> context)
    {
        var services = context.Services;
        services.AddSingleton<IOptions<ModelQueryPaginationOptions>>(Options.Create(Option.Pagination));
        services.AddSingleton<SnapshotFactoryMemoryProvider>();
        services.AddSingleton<IModelQuerySnapshotFactory>(provider =>
            provider.GetRequiredService<SnapshotFactoryMemoryProvider>());
        services.AddSingleton(typeof(IModelQuerySnapshot<>), typeof(SnapshotMemoryProvider<>));
        services.AddTransient(typeof(IModelQuery<>), typeof(ModelQueryProvider<>));
        services.AddTransient(typeof(IModelQueryExpressionTokenizer<>),
            typeof(ExpressionTokenizer<>));
        services.AddTransient<IModelQueryValueConverter, TypeConverter>();
    }
}

/// <summary>
/// Configures ModelQuery discovery and expression behavior for one Monica host.
/// </summary>
public class ModuleModelQueryOption : ModuleOptions<ModuleModelQuery>
{
    /// <summary>Gets the host defaults and maximums applied to model query paging.</summary>
    public ModelQueryPaginationOptions Pagination { get; } = new();

    /// <summary>
    /// Requires <c>QueryField</c> on every included property, including navigation properties and nested fields.
    /// Defaults to <see langword="false"/>; a model annotation can override this setting.
    /// </summary>
    public bool RequireFieldAnnotation { get; set; }

    /// <summary>
    /// Omits navigation paths from fallback query names. Defaults to <see langword="false"/>.
    /// A model or field annotation can override this setting; nested identifiers retain their path.
    /// </summary>
    public bool OmitNavigationPrefix { get; set; }

    /// <summary>
    /// Restores the navigation path when an unqualified fallback query name conflicts with an earlier name,
    /// ignoring case. Defaults to <see langword="false"/>. Remaining duplicate names cause snapshot creation to fail.
    /// </summary>
    public bool AutoQualifyConflictingNames { get; set; }

    /// <summary>
    /// Includes properties marked with <c>JsonIgnoreAttribute</c> unless another rule excludes them.
    /// Defaults to <see langword="false"/>; <c>QueryField</c> also includes such a property unless excluded.
    /// </summary>
    public bool IncludeJsonIgnoredProperties { get; set; }

    /// <summary>
    /// Includes properties marked with <c>NotMappedAttribute</c> unless another rule excludes them.
    /// Defaults to <see langword="false"/>; <c>QueryField</c> also includes such a property unless excluded.
    /// </summary>
    public bool IncludeNotMappedProperties { get; set; }

    /// <summary>
    /// Throws when a model contains unsupported field types. Defaults to <see langword="false"/>, which skips them.
    /// </summary>
    public bool ThrowOnUnsupportedFieldType { get; set; }

}
