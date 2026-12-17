using Monica.Core.Authorization.Models;
using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Diagnostics.Services;
using Monica.Core.Modularity.Models;
using Monica.Core.Modularity.Metrics;
using Monica.Core.Results;

namespace Monica.Core.Modularity.Diagnostics.Facades;

/// <summary>
/// Provides scoped, read-only module diagnostics for local UI and host integration boundaries.
/// </summary>
public sealed class ModuleDiagnosticsFacade
{
    private readonly ModuleDiagnosticsService _diagnostics;
    private readonly ModuleInitMetrics _metrics;
    private readonly ILogger<ModuleDiagnosticsFacade> _logger;

    private readonly IPermissionCatalog _catalog;
    private readonly IPermissionAuthorizer _authorizer;

    internal ModuleDiagnosticsFacade(
        IPermissionAuthorizer authorizer,
        IPermissionCatalog catalog,
        ModuleDiagnosticsService diagnostics,
        ModuleInitMetrics metrics,
        ILogger<ModuleDiagnosticsFacade> logger)
    {
        _authorizer = authorizer;
        _catalog = catalog;
        _diagnostics = diagnostics;
        _metrics = metrics;
        _logger = logger;
    }

    /// <summary>Returns topology and rule metadata for callers granted <see cref="ModuleSystemPermissions.ViewCatalog"/>.</summary>
    /// <remarks>This read does not grant access to full diagnostics, policy sources, options or exports.</remarks>
    public Task<Result<ModuleCatalogSnapshot>> GetCatalogAsync(CancellationToken cancellationToken = default)
        => ExecuteAsync(() => ModuleCatalogSnapshot.Create(_diagnostics.GetSnapshot(), _catalog.Policies),
            "Failed to read the module catalog.", ModuleSystemPermissions.ViewCatalog, cancellationToken);

    /// <summary>Reads the host's compiled policies without resolving rules or evaluating grants for other callers.</summary>
    public async Task<Result<IReadOnlyList<PermissionPolicySnapshot>>> GetPermissionsAsync(CancellationToken cancellationToken = default)
    {
        var decision = await _authorizer.AuthorizeAsync(ModuleSystemPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<PermissionPolicySnapshot>>();

        return Result.Success(_catalog.Policies);
    }

    /// <summary>Gets one immutable, revisioned diagnostics snapshot.</summary>
    public Task<Result<ModuleDiagnosticsSnapshot>> GetSnapshotAsync()
    {
        return ExecuteAsync(
            () =>
            {
                var snapshot = _diagnostics.GetSnapshot();
                _metrics.Observe(snapshot);
                return snapshot;
            },
            "Failed to build the module diagnostics snapshot.");
    }

    /// <summary>Explains an active or disabled module for callers granted <see cref="ModuleSystemPermissions.View"/>.</summary>
    /// <remarks>Use a key from this host. The result contains portable IDs and no option values.</remarks>
    public Task<Result<ModuleExplanation>> ExplainModuleAsync(
        ModuleKey moduleKey, CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _diagnostics.ExplainModule(moduleKey),
            "Failed to explain the module.", ModuleSystemPermissions.View, cancellationToken);

    /// <summary>Gets the lazily cached assembly-resolution and type-scan inventory.</summary>
    public Task<Result<TypeDiscoveryAssemblyInventory>> GetAssemblyInventoryAsync()
    {
        return ExecuteAsync(
            _diagnostics.GetAssemblyInventory,
            "Failed to load the type-discovery assembly inventory.");
    }

    /// <summary>Gets current per-resource activation observations independently of the immutable startup snapshot.</summary>
    /// <remarks>Held factories remain opaque. Native prerequisite updates can change later observations; reading never starts work.</remarks>
    public Task<Result<IReadOnlyList<ResourceActivationObservation>>> GetResourceActivationsAsync() => ExecuteAsync(
        _diagnostics.GetResourceActivations, "Failed to load resource activation observations.");

    /// <summary>
    /// Gets a complete public-property catalog with bounded values for one module's finalized default options.
    /// </summary>
    /// <param name="moduleKey">The host-local module diagnostic key.</param>
    public Task<Result<ModuleOptionDiagnostics>> GetModuleOptionsAsync(ModuleKey moduleKey)
    {
        return ExecuteAsync(
            () => _diagnostics.GetModuleOptions(moduleKey),
            "Failed to load the module option diagnostics.");
    }

    /// <summary>
    /// Gets a complete public-property catalog with bounded values for a named option profile or an explicitly
    /// permitted default fallback.
    /// </summary>
    /// <param name="moduleKey">The host-local module diagnostic key.</param>
    /// <param name="selector">The exact profile-selection and fallback behavior.</param>
    public Task<Result<ModuleOptionDiagnostics>> GetModuleOptionsAsync(
        ModuleKey moduleKey,
        ModuleOptionProfileSelector selector)
    {
        return ExecuteAsync(
            () =>
            {
                ArgumentNullException.ThrowIfNull(selector);
                return _diagnostics.GetModuleOptions(moduleKey, selector);
            },
            "Failed to load the module option diagnostics.");
    }

    /// <summary>
    /// Creates a portable baseline without option values, assembly paths, stack traces, or raw exception details.
    /// </summary>
    public Task<Result<ModuleDiagnosticsExport>> CreateExportAsync()
    {
        return ExecuteAsync(
            _diagnostics.CreateExport,
            "Failed to create the module diagnostics export.");
    }

    private async Task<Result<T>> ExecuteAsync<T>(Func<T> action, string publicFailureMessage,
        string permission = ModuleSystemPermissions.View, CancellationToken cancellationToken = default)
    {
        var decision = await _authorizer.AuthorizeAsync(permission, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<T>();

        try
        {
            return Result.Success(action());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "{FailureMessage}", publicFailureMessage);
            return Result.Failure<T>(publicFailureMessage);
        }
    }
}
