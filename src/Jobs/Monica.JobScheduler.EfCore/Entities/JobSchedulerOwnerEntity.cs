namespace Monica.JobScheduler.EfCore.Entities;

internal sealed class JobSchedulerOwnerEntity
{
    public string SchedulerScopeKey { get; set; } = null!;
    public string OwnerKey { get; set; } = null!;
    public long? PublicationRevision { get; set; }
    public string ManifestHash { get; set; } = null!;
    public long ManifestPublishedAtUtcTicks { get; set; }
    public long LastObservedAtUtcTicks { get; set; }
    public long? RetiredAtUtcTicks { get; set; }
}
