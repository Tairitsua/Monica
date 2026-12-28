using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using Monica.DevOps.UI.Git.Pages;
using Monica.UI.Routing;

namespace Monica.DevOps.UI.Git.Support;

/// <summary>The three operational views in the Git workspace.</summary>
public enum GitWorkspacePageKind
{
    /// <summary>Working-copy status, runtime timeline, and inventory.</summary>
    Repositories,
    /// <summary>Retained sync and deletion activity.</summary>
    History,
    /// <summary>Credential registration and resolver evidence.</summary>
    Credentials
}

/// <summary>Builds portable Git filters and evidence selections without component-local selection state.</summary>
public sealed class GitWorkspaceRoute(NavigationManager navigation, GitWorkspacePageKind kind)
{
    /// <summary>Gets the path of the current view.</summary>
    public string Path => PathFor(kind);

    internal string? Repository => Value(RepositoryKey);
    internal string? Event => Value("event");
    internal string? Credential => Value("inspectCred");
    internal bool HasEvidence => Repository is not null || Event is not null || Credential is not null;
    internal string FilterKeys => kind switch
    {
        GitWorkspacePageKind.History => "q repo trigger outcome hour",
        GitWorkspacePageKind.Credentials => "q type",
        _ => "q sort states dirty credential window"
    };
    private string RepositoryKey => kind == GitWorkspacePageKind.History ? "inspectRepo" : "repo";

    internal static string PathFor(GitWorkspacePageKind page) => page switch
    {
        GitWorkspacePageKind.History => WorkbenchRoutes.GitHistory,
        GitWorkspacePageKind.Credentials => WorkbenchRoutes.GitCredentials,
        _ => WorkbenchRoutes.GitRepositories
    };

    internal static string Href(GitWorkspacePageKind page) => PathFor(page).TrimStart('/');

    internal string? Value(string key) =>
        QueryHelpers.ParseQuery(navigation.ToAbsoluteUri(navigation.Uri).Query).TryGetValue(key, out var values)
            && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    internal string Link(params (string Key, string? Value)[] changes)
    {
        var pairs = QueryHelpers.ParseQuery(navigation.ToAbsoluteUri(navigation.Uri).Query)
            .ToDictionary(pair => pair.Key, pair => (string?)pair.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in changes)
        {
            if (string.IsNullOrEmpty(value))
                pairs.Remove(key);
            else
                pairs[key] = value;
        }

        return QueryHelpers.AddQueryString(Href(kind), pairs);
    }

    internal void Filter(params (string Key, string? Value)[] changes)
    {
        var target = Link(changes);
        if (!string.Equals(navigation.ToAbsoluteUri(target).AbsoluteUri, navigation.Uri, StringComparison.Ordinal))
            navigation.NavigateTo(target, replace: true);
    }

    internal string InspectRepository(string id) => Link((RepositoryKey, id), ("event", null), ("inspectCred", null));

    internal string InspectEvent(Guid id, string? fromRepository = null) =>
        Link((RepositoryKey, fromRepository), ("event", id.ToString("N")), ("inspectCred", null));

    internal string InspectCredential(string id, string? fromRepository = null) =>
        kind == GitWorkspacePageKind.Credentials
            ? Link((RepositoryKey, null), ("event", null), ("inspectCred", id), ("credential", id))
            : Link((RepositoryKey, fromRepository), ("event", null), ("inspectCred", id));

    internal string WithoutEvidence() => Link((RepositoryKey, null), ("event", null), ("inspectCred", null));

    internal static string RepositoriesForCredential(string id) =>
        QueryHelpers.AddQueryString(Href(GitWorkspacePageKind.Repositories), "credential", id);

    internal static string CredentialPage(string id) =>
        QueryHelpers.AddQueryString(Href(GitWorkspacePageKind.Credentials), "credential", id);

    internal static string HistoryForRepository(string id) =>
        QueryHelpers.AddQueryString(Href(GitWorkspacePageKind.History), "repo", id);
}
