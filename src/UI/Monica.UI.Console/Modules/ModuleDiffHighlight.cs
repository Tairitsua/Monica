using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.UIDiffHighlight.Abstractions;
using Monica.UI.UIDiffHighlight.Abstractions.Internal;
using Monica.UI.UIDiffHighlight.Facades;
using Monica.UI.UIDiffHighlight.Models;
using Monica.UI.UIDiffHighlight.Services;
using Monica.UI.UIDiffHighlight.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Registers shared diff computation and rendering without mapping HTTP endpoints.
/// </summary>
public class ModuleDiffHighlight : MonicaModule<ModuleDiffHighlightOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(DiffHighlightPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(DiffHighlightPermissions.View);
            }, typeof(ModuleDiffHighlight)));
    }

    /// <summary>
    /// Registers the diff highlighting services, facade, and rendering strategies.
    /// </summary>
    /// <param name="context">The typed module composition context.</param>
    public override void ConfigureServices(ModuleContext<ModuleDiffHighlightOption> context)
    {
        var services = context.Services;
        services.AddScoped<IDiffHighlight, DiffHighlightService>();
        services.AddScoped<DiffHighlightFacade>();

        services.AddTransient<IDiffAlgorithm, SimpleMyersDiffAlgorithm>();
        services.AddTransient<HtmlDiffRenderer>();
        services.AddTransient<MarkdownDiffRenderer>();
        services.AddTransient<PlainTextDiffRenderer>();

        var customRendererFactory = Option.CustomRendererFactory;
        if (customRendererFactory is not null)
        {
            services.AddSingleton<IDiffHighlightRenderer>(_ => customRendererFactory());
            Logger.LogDebug("Registered a custom diff highlight renderer.");
        }
    }
}

public static class ModuleDiffHighlightBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the DiffHighlight module.
        /// </summary>
        public ModuleRegistration<ModuleDiffHighlight, ModuleDiffHighlightOption> AddDiffHighlight(
            Action<ModuleDiffHighlightOption>? action = null)
        {
            return builder.AddModule<ModuleDiffHighlight, ModuleDiffHighlightOption>(action);
        }
    }
}

/// <summary>
/// Configuration options for the diff highlight module.
/// </summary>
public class ModuleDiffHighlightOption : ModuleOptions<ModuleDiffHighlight>
{
    /// <summary>
    /// Default diff mode.
    /// </summary>
    public EDiffHighlightMode DefaultMode { get; set; } = EDiffHighlightMode.Line;

    /// <summary>
    /// Default output format.
    /// </summary>
    public EDiffOutputFormat DefaultOutputFormat { get; set; } = EDiffOutputFormat.Html;

    /// <summary>
    /// Default style configuration.
    /// </summary>
    public DiffHighlightStyle DefaultStyle { get; set; } = new();

    /// <summary>
    /// Ignores whitespace.
    /// </summary>
    public bool IgnoreWhitespace { get; set; } = false;

    /// <summary>
    /// Ignores character casing.
    /// </summary>
    public bool IgnoreCase { get; set; } = false;

    /// <summary>
    /// Default number of context lines.
    /// </summary>
    public int DefaultContextLines { get; set; } = 3;

    /// <summary>
    /// Maximum character-level diff length.
    /// </summary>
    public int MaxCharacterDiffLength { get; set; } = 1000;

    /// <summary>
    /// Factory for a custom renderer.
    /// </summary>
    public Func<IDiffHighlightRenderer>? CustomRendererFactory { get; set; }

    /// <summary>
    /// Enables performance monitoring.
    /// </summary>
    public bool EnablePerformanceMonitoring { get; set; } = true;

    /// <summary>
    /// Builds the default runtime diff options.
    /// </summary>
    /// <returns>The default diff options.</returns>
    public DiffHighlightOptions GetDefaultOptions()
    {
        return new DiffHighlightOptions
        {
            Mode = DefaultMode,
            OutputFormat = DefaultOutputFormat,
            IgnoreWhitespace = IgnoreWhitespace,
            IgnoreCase = IgnoreCase,
            ContextLines = DefaultContextLines,
            MaxCharacterDiffLength = MaxCharacterDiffLength,
            Style = DefaultStyle
        };
    }
}
