using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Localization;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Maps one persisted cursor per definition to a shared ordinal clock and inventory filter.</summary>
internal static class JobCatalogCursor
{
    internal static string Key(JobOperationalSummary row) => !row.Definition.IsPresent ? "Unpublished"
        : row.RecurringScheduleStatus == JobRecurringScheduleStatus.Scheduled && row.NextOccurrenceUtc is { } next
            ? next.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
            : row.RecurringScheduleStatus.ToString();

    internal static string Label(string key, SchedulerTimePresentation time, IStringLocalizer<JobSchedulerResource> localizer)
    {
        if (long.TryParse(key, CultureInfo.InvariantCulture, out var ms) && ms is >= -62135596800000 and <= 253402300799999)
            return time.FormatTimestamp(DateTimeOffset.FromUnixTimeMilliseconds(ms));

        return key switch
        {
            "NotRecurring" => localizer["Catalog:OnDemand"],
            "Suspended" or "Unpublished" or "AwaitingSynchronization" or "Exhausted" => localizer[$"Architecture:Schedule:{key}"],
            _ => key
        };
    }

    internal static string FilterUrl(NavigationManager navigation, string key, string? value) =>
        navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { [key] = value, ["instanceId"] = null });
}
