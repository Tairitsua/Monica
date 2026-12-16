using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;

namespace Monica.UI.Hosting;

/// <summary>Optional document-local callbacks, cascaded by a layout owner around the interactive router.</summary>
/// <param name="RouteChanged">Synchronizes presentation after the current access check has completed.</param>
/// <param name="ResolveHomeAsync">Finds a local recovery link excluding the current route. Defaults to no link.</param>
public sealed record PagePresentation(
    Action<Type, PageDefinition?, PageAccessStatus> RouteChanged,
    Func<string, CancellationToken, Task<string?>>? ResolveHomeAsync = null);
