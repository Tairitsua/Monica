using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;

namespace Monica.Modules;

/// <summary>Composes the standard server-side application UI profile.</summary>
public static class ModuleApplicationUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Adds UI hosting and per-operation application dispatch without the default navigation shell.</summary>
        /// <remarks>Uses the host's AuthenticationStateProvider. Configure authentication, page assemblies and the product layout in the host.</remarks>
        public ModuleRegistration<ModuleApplicationUI, ModuleApplicationUIOption> AddApplicationUI(
            Action<ModuleApplicationUIOption>? configure = null)
            => builder.AddModule<ModuleApplicationUI, ModuleApplicationUIOption>(configure);
    }
}

/// <summary>Bridges a server UI circuit to the shared application execution pipeline.</summary>
public class ModuleApplicationUI : MonicaModule<ModuleApplicationUIOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleApplication>();
        module.Require<ModuleUIHost>();
    }

}

/// <summary>Configures server-side application UI integration.</summary>
public class ModuleApplicationUIOption : ModuleOptions<ModuleApplicationUI>;
