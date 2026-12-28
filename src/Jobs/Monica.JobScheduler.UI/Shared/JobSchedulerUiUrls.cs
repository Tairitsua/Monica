using Microsoft.AspNetCore.Components;
using Monica.JobScheduler.Models;
using Monica.UI.Routing;

namespace Monica.JobScheduler.UI.Shared;

/// <summary>Builds links relative to the application base and keeps route identity independent of its mount.</summary>
internal static class JobSchedulerUiUrls
{
    /// <summary>Builds the owner-scoped detail link with the current scheduler location as its return target.</summary>
    internal static string JobDefinition(JobId jobId, NavigationManager navigation)
    {
        var current = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        return JobDefinition(jobId)
            + $"?return={Uri.EscapeDataString(current)}";
    }

    /// <summary>Builds the owner-scoped definition link without a return location.</summary>
    internal static string JobDefinition(JobId jobId) =>
        $"{WorkbenchRoutes.JobCatalog.TrimStart('/')}/{Uri.EscapeDataString(jobId.OwnerKey)}/{Uri.EscapeDataString(jobId.JobKey)}";

    /// <summary>Returns the current route without the deployment prefix, query or fragment.</summary>
    internal static string CurrentPath(NavigationManager navigation)
    {
        var relative = navigation.ToBaseRelativePath(navigation.Uri);
        var end = relative.AsSpan().IndexOfAny('?', '#');
        return (end < 0 ? relative : relative[..end]).TrimEnd('/');
    }

    /// <summary>Only returns to this scheduler, including when the host is mounted below another application.</summary>
    internal static string ReturnLink(NavigationManager navigation, string? target)
    {
        if (target is not null && target.StartsWith(WorkbenchRoutes.Jobs, StringComparison.Ordinal))
        {
            var relative = target[1..];
            var root = navigation.ToAbsoluteUri(WorkbenchRoutes.Jobs.TrimStart('/') + "/");
            if (Uri.TryCreate(new Uri(navigation.BaseUri), relative, out var destination)
                && (root.IsBaseOf(destination) || destination.AbsolutePath == root.AbsolutePath.TrimEnd('/')))
            {
                return relative;
            }
        }

        return WorkbenchRoutes.JobCatalog.TrimStart('/');
    }
}
