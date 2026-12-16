using Microsoft.AspNetCore.Components;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.UI.Pages;

namespace Monica.JobScheduler.UI.UIJobScheduler.Shared;

/// <summary>Builds links relative to the application base and keeps route identity independent of its mount.</summary>
internal static class JobSchedulerUiUrls
{
    /// <summary>Builds the owner-scoped detail link with the current scheduler location as its return target.</summary>
    internal static string JobDefinition(JobId jobId, NavigationManager navigation)
    {
        var current = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        return $"job-scheduler/jobs/{Uri.EscapeDataString(jobId.OwnerKey)}/{Uri.EscapeDataString(jobId.JobKey)}"
            + $"?return={Uri.EscapeDataString(current)}";
    }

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
        if (target is not null && target.StartsWith("/job-scheduler", StringComparison.Ordinal))
        {
            var relative = target[1..];
            var root = navigation.ToAbsoluteUri("job-scheduler/");
            if (Uri.TryCreate(new Uri(navigation.BaseUri), relative, out var destination)
                && (root.IsBaseOf(destination) || destination.AbsolutePath == root.AbsolutePath.TrimEnd('/')))
            {
                return relative;
            }
        }

        return JobCatalogPage.PAGE_URL.TrimStart('/');
    }
}
