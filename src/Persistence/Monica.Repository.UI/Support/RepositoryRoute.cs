using Microsoft.AspNetCore.WebUtilities;
using Monica.Repository.UI.Pages;

namespace Monica.Repository.UI.Support;

internal static class RepositoryRoute
{
    internal static string For(string path, params (string Key, string? Value)[] query) =>
        QueryHelpers.AddQueryString(path.TrimStart('/'), query.Where(item => !string.IsNullOrEmpty(item.Value))
            .ToDictionary(item => item.Key, item => item.Value));

    internal static string Overview(params (string Key, string? Value)[] query) => For(RepositoryDashboardPage.PAGE_URL, query);

    internal static string Activity(string? contextId) => For(RepositoryActivityPage.PAGE_URL, ("context", contextId));

    internal static string Migrations(string? contextId) => For(RepositoryMigrationsPage.PAGE_URL, ("context", contextId));
}
