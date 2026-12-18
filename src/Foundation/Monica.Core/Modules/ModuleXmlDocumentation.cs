using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.Core.XmlDocumentation.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleXmlDocumentationBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the XML documentation module.
        /// </summary>
        public ModuleRegistration<ModuleXmlDocumentation, ModuleXmlDocumentationOption> AddXmlDocumentation(
            Action<ModuleXmlDocumentationOption>? action = null)
        {
            return builder.AddModule<ModuleXmlDocumentation, ModuleXmlDocumentationOption>(action);
        }
    }
}

/// <summary>
/// Provides XML documentation lookup.
/// </summary>
public class ModuleXmlDocumentation : MonicaModule<ModuleXmlDocumentationOption>
{
    /// <summary>
    /// Configures services.
    /// </summary>
    /// <param name="context">The module-owned service registration context.</param>
    public override void ConfigureServices(ModuleContext<ModuleXmlDocumentationOption> context)
    {
        context.Services.AddSingleton<IXmlDocumentationService, XmlDocumentationService>();
    }
}

/// <summary>
/// Configures XML documentation inspection for one Monica host.
/// </summary>
public class ModuleXmlDocumentationOption : ModuleOptions<ModuleXmlDocumentation>;
