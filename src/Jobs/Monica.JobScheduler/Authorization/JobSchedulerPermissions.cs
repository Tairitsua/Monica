namespace Monica.Modules;

/// <summary>Identifies the configured scheduler scope and the affected job or owner.</summary>
/// <param name="SchedulerScopeKey">The scope selected by the host.</param>
/// <param name="OwnerKey">The exact workload owner.</param>
/// <param name="JobKey">The owner-scoped job key, omitted for owner retirement.</param>
public sealed record JobAuthorizationResource(string SchedulerScopeKey, string OwnerKey, string? JobKey = null);

/// <summary>Independent operational permissions for the scoped scheduler facade and workbench.</summary>
public static class JobSchedulerPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "JobScheduler";
    /// <summary>Inspect scheduling state, execution metadata and maintenance previews.</summary>
    public const string View = "JobScheduler.View";
    /// <summary>Read execution arguments and unredacted history messages.</summary>
    public const string ViewSensitive = "JobScheduler.ViewSensitive";
    /// <summary>Enqueue a triggered job or run a recurring job immediately.</summary>
    public const string Trigger = "JobScheduler.Trigger";
    /// <summary>Cancel an execution, including queued work during definition removal.</summary>
    public const string Cancel = "JobScheduler.Cancel";
    /// <summary>Replace a job policy, including pause and resume.</summary>
    public const string UpdatePolicy = "JobScheduler.UpdatePolicy";
    /// <summary>Remove an obsolete job definition.</summary>
    public const string RemoveDefinition = "JobScheduler.RemoveDefinition";
    /// <summary>Permanently retire a scheduler owner.</summary>
    public const string RetireOwner = "JobScheduler.RetireOwner";
}
