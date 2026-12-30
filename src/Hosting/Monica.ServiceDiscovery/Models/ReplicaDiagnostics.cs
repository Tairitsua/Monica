using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;

namespace Monica.ServiceDiscovery.Models;

/// <summary>Small heartbeat marker. The last outcome can lag publication by one heartbeat.</summary>
public sealed record ReplicaPublication(Guid RunId, DateTimeOffset StartedAt, bool Enabled,
    DateTimeOffset? PublishedAt = null, bool Failed = false);

/// <summary>Bounded last-known evidence for one host lifetime, independent of the membership lease.</summary>
/// <remarks>Null role or readiness fields carry no conclusion. A null readiness endpoint flag also covers restricted access.</remarks>
public sealed record ReplicaSummary(string? Scope, string AppId, string InstanceId, Guid RunId,
    DateTimeOffset StartedAt, DateTimeOffset CapturedAt, string? Version,
    IReadOnlyList<ReplicaResource> Resources, IReadOnlyList<RegisteredRoleHealth>? Roles,
    bool? HasReadinessEndpoint, ReadinessProbeSnapshot? Readiness, bool Truncated);

/// <summary>Owner facts with a logical comparison key. Counters describe this registration only.
/// No reason, log entry, exception message, payload or configuration is exported.</summary>
public sealed record ReplicaResource(string Key, string? RoleId, string State, RuntimeResourceHealth Health,
    DateTime UpdatedAt, DateTime? LastHeartbeatAt, DateTime? LastProgressAt, long? Completed,
    long? ExceptionCount, DateTime? LastExceptionAt, RuntimeDeliveryProgress? Inbound, RuntimeDeliveryProgress? Outbound)
{
    /// <summary>Entries still retained locally, independent of the cumulative exception count.</summary>
    public int? RetainedExceptions { get; init; }
}

/// <summary>Application-scoped read. Truncated means more retained keys existed than the history budget.</summary>
public sealed record ReplicaSummaries(IReadOnlyList<ReplicaSummary> Runs, bool Truncated);
