using System.Collections.Frozen;
using Monica.Core;

namespace Monica.AI.Skills.Internal.ModuleCatalog;

/// <summary>
/// Reads loaded module strategy types from Monica's module registry snapshot.
/// </summary>
internal sealed class ModuleRegistryLoadedModuleCatalog(MonicaApplication application) : ILoadedModuleCatalog
{
    /// <inheritdoc />
    public IReadOnlySet<Type> GetLoadedModuleTypes()
    {
        return application.Modules.RuntimeSnapshots
            .Select(static snapshot => snapshot.ModuleType)
            .ToFrozenSet();
    }
}
