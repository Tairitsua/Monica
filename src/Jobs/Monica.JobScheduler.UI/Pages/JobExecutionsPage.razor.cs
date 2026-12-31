using System.Text.Json;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.UI.Localization;

namespace Monica.JobScheduler.UI.Pages;

/// <summary>Routes an execution ledger with route-held filters and component-owned native dialogs.</summary>
public partial class JobExecutionsPage
{

    private ExecutionLedgerContent? _ledger;

    private bool TrySelectExecution(JsonElement parameters)
    {
        // A bare identity can be inspected in place. Explicit filter requests still use the route.
        var view = parameters.Deserialize<ExecutionView>(JsonSerializerOptions.Web);
        return view is { InstanceId: { } id, Owner: null, Job: null, States: null, From: null, To: null, Search: null }
            && _ledger?.TryInspect(id) == true;
    }

    private IReadOnlyList<string> _runtimeOwners = [];

    [Inject]
    private IStringLocalizer<JobSchedulerResource> L { get; set; } = null!;

    /// <summary>
    /// Gets or sets the optional comma-separated execution-state filter. Query changes admit a new immutable read intent.
    /// </summary>
    [SupplyParameterFromQuery(Name = "states")]
    public string? InitialStates { get; set; }

    /// <summary>
    /// Gets or sets the exact, opaque execution identifier to search and inspect initially.
    /// The ledger retains its identifier substring-search semantics; the inspector loads this unnormalized ID.
    /// </summary>
    [SupplyParameterFromQuery(Name = "instanceId")]
    public string? InitialInstanceId { get; set; }

    /// <summary>Gets the exact owner scope carried by a cross-page drilldown.</summary>
    [SupplyParameterFromQuery(Name = "owner")] public string? InitialOwner { get; set; }
    /// <summary>Gets the exact job scope carried by a cross-page drilldown.</summary>
    [SupplyParameterFromQuery(Name = "job")] public string? InitialJob { get; set; }
    /// <summary>Gets the inclusive UTC query bound as an exact offset-qualified ISO instant or Unix milliseconds.</summary>
    [SupplyParameterFromQuery(Name = "from")] public string? InitialFrom { get; set; }
    /// <summary>Gets the exclusive UTC query bound as an exact offset-qualified ISO instant or Unix milliseconds.</summary>
    [SupplyParameterFromQuery(Name = "to")] public string? InitialTo { get; set; }
    /// <summary>Gets the route-held case-insensitive identifier search.</summary>
    [SupplyParameterFromQuery(Name = "q")] public string? InitialSearch { get; set; }
    /// <summary>Gets the route-held rolling range preset.</summary>
    [SupplyParameterFromQuery(Name = "range")] public string? InitialRange { get; set; }
    /// <summary>Gets the interval basis. Analytics uses completed; ordinary entry uses creation.</summary>
    [SupplyParameterFromQuery(Name = "time")] public string? InitialTime { get; set; }

    [SupplyParameterFromQuery(Name = "fromDay")] private string? FirstDay { get; set; }

    [SupplyParameterFromQuery(Name = "toDay")] private string? LastDay { get; set; }

    [SupplyParameterFromQuery(Name = "sort")] private string? Sort { get; set; }

    [SupplyParameterFromQuery(Name = "dir")] private string? Direction { get; set; }

    [SupplyParameterFromQuery(Name = "page")] private string? Page { get; set; }

    [SupplyParameterFromQuery(Name = "size")] private string? Size { get; set; }
}
