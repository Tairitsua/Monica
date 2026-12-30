namespace Monica.AI.Skills.Internal.ModuleCatalog;

/// <summary>
/// Provides the set of modules loaded in the current Monica host.
/// </summary>
public interface ILoadedModuleCatalog
{
    /// <summary>
    /// Gets all loaded module strategy types.
    /// </summary>
    IReadOnlySet<Type> GetLoadedModuleTypes();
}
