using Monica.Core.Modularity.Diagnostics.Facades;

namespace Monica.Core.UI.ModuleSystem.State;

/// <summary>
/// Creates one explicitly page-owned module diagnostics session without extending its lifetime through dependency injection.
/// </summary>
public sealed class ModuleSystemWorkbenchSessionFactory
{
    private readonly ModuleDiagnosticsCalls _calls;

    /// <summary>Creates a factory backed by the host-local diagnostics facade.</summary>
    public ModuleSystemWorkbenchSessionFactory(ModuleDiagnosticsFacade diagnostics)
        : this(new ModuleDiagnosticsCalls(
            diagnostics.GetSnapshotAsync,
            diagnostics.GetAssemblyInventoryAsync,
            diagnostics.GetModuleOptionsAsync,
            diagnostics.CreateExportAsync,
            diagnostics.GetResourceActivationsAsync,
            diagnostics.ExplainModuleAsync))
    {
    }

    internal ModuleSystemWorkbenchSessionFactory(ModuleDiagnosticsCalls calls)
    {
        _calls = calls;
    }

    /// <summary>
    /// Creates a fresh workbench session owned by one rendered page instance.
    /// </summary>
    /// <param name="authorize">
    /// Re-evaluates the current circuit before every facade boundary so authentication changes take effect immediately.
    /// </param>
    public ModuleSystemWorkbenchSession Create(Func<Task<bool>> authorize) => new(_calls, authorize);
}
