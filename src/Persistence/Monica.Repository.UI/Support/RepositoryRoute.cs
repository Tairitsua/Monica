using Microsoft.AspNetCore.WebUtilities;
using Monica.UI.Routing;

namespace Monica.Repository.UI.Support;

internal static class RepositoryRoute
{
    internal static string For(string path, params (string Key, string? Value)[] query) =>
        QueryHelpers.AddQueryString(path.TrimStart('/'), query.Where(item => !string.IsNullOrEmpty(item.Value))
            .ToDictionary(item => item.Key, item => item.Value));

    internal static string Overview(params (string Key, string? Value)[] query) => For(WorkbenchRoutes.Repository, query);

    internal static string Activity(string? contextId) => For(WorkbenchRoutes.RepositoryActivity, ("context", contextId));

    internal static string Migrations(string? contextId) => For(WorkbenchRoutes.RepositoryMigrations, ("context", contextId));
}
