using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Monica.Core.ObservableInstance.Models;

/// <summary>Health reported by the owner. An unknown outcome carries no evidence of success or failure.</summary>
public enum RuntimeResourceHealth { Unknown, Initializing, Healthy, Degraded, Unhealthy }

/// <summary>A passive, host-local reading. Never materialize resources or run probes to supply a reading.</summary>
/// <param name="InstanceId">Stable resource key within the host.</param>
/// <param name="RegistrationId">Unique key for this registration. Retain across reconnects, rotate on replacement.</param>
/// <param name="Name">Operator-facing name.</param>
/// <param name="ResourceType">Implementation or setup declaration, not a proxy type.</param>
/// <param name="GroupId">Optional grouping for inspection.</param>
/// <param name="RoleId">Static assignment, null for host infrastructure.</param>
/// <param name="State">Current owner-defined lifecycle state.</param>
/// <param name="Health">Owner's current assessment, independent of retained logs.</param>
/// <param name="RegisteredAt">UTC registration time.</param>
/// <param name="UpdatedAt">UTC time of the last relevant state change.</param>
/// <param name="Reason">Optional safe current status, without secrets or raw payloads.</param>
/// <param name="InstanceKey">Optional keyed-service identity.</param>
/// <param name="LastProgressAt">Last confirmed work progress in UTC, not a heartbeat.</param>
/// <param name="Completed">Number of completed work units when known.</param>
public sealed record RuntimeResource(string InstanceId, string RegistrationId, string Name, [property: JsonIgnore] Type ResourceType,
    string? GroupId, string? RoleId, string State, RuntimeResourceHealth Health, DateTime RegisteredAt,
    DateTime UpdatedAt, string? Reason = null, string? InstanceKey = null, DateTime? LastProgressAt = null,
    long? Completed = null)
{
    /// <summary>Full declaration name for readers outside the host.</summary>
    public string ResourceTypeName => ResourceType.FullName ?? ResourceType.Name;

    /// <summary>Last heartbeat time, distinct from progress on a delivery or a business operation.</summary>
    public DateTime? LastHeartbeatAt { get; init; }

    /// <summary>Optional owner-supplied resource kind for links to a domain-specific workbench.</summary>
    public string? Kind { get; init; }

    /// <summary>Inbound delivery progress when reported by the owner. Null means unsupported.</summary>
    public RuntimeDeliveryProgress? Inbound { get; init; }

    /// <summary>Outbound delivery progress when reported by the owner. Null means unsupported.</summary>
    public RuntimeDeliveryProgress? Outbound { get; init; }
}

/// <summary>One direction of a delivery pipeline. Counters belong to one registration. Timestamps are UTC.</summary>
public readonly record struct RuntimeDeliveryProgress(long Received, DateTime? LastReceivedAt, long Completed,
    DateTime? LastCompletedAt, long Failed, long Filtered, long Cancelled);

/// <summary>Contributes already materialized resources. Singleton implementations must support concurrent readers.</summary>
public interface IRuntimeResourceSource
{
    /// <summary>Reads current facts without I/O, activation, probes or historical evidence.</summary>
    IEnumerable<RuntimeResource> GetResources();
}

/// <summary>One detached exception event. Details can be incomplete; see <see cref="CaptureError"/>.</summary>
public sealed record ExceptionEvidence(long Sequence, DateTime Timestamp, string Category, string Message,
    string TypeName, string Details, string? CaptureError, string? TraceId, string? SpanId, LogLevel Level, EventId EventId)
{
    /// <summary>Bounded original log template, without arbitrary argument values.</summary>
    public string? Template { get; init; }

    /// <summary>Optional operation identifier supplied in structured log state.</summary>
    public string? OperationId { get; init; }

    /// <summary>Optional invocation identifier, never used to allocate a retention window.</summary>
    public string? InvocationId { get; init; }

    /// <summary>Optional message correlation supplied by the sender or consumer.</summary>
    public string? MessageId { get; init; }
    /// <summary>Optional job or task execution correlation.</summary>
    public string? ExecutionId { get; init; }

    /// <summary>Optional delivery direction.</summary>
    public string? Direction { get; init; }
    /// <summary>Zero-based delivery stage, when known.</summary>
    public int? StageIndex { get; init; }
    /// <summary>Declared component at the failure boundary.</summary>
    public string? ComponentType { get; init; }
}

/// <summary>One coherent view of observed events. Entries are ordered by sequence, empty on summary reads.</summary>
/// <remarks>Counts cover accepted logs only. Partial counts overlap Total. Clearing does not reset lifetime counters.
/// LastAt is the latest observation time, even after clearing. Incomplete marks a collection gap.
/// Ordinary ring rollover is counted separately in Evicted.</remarks>
public sealed record ExceptionWindow(long Total, int Capacity, int Retained, long Cleared, long Evicted, long Partial,
    bool Incomplete, DateTime? LastAt, IReadOnlyList<ExceptionEvidence> Entries);

/// <summary>Optional process-local store. Consumers must authorize access and resolve the current registration first.</summary>
public interface IExceptionMonitor
{
    /// <summary>Reads counters without copying history unless details were explicitly requested.</summary>
    ExceptionWindow Read(string instanceId, string registrationId, bool includeDetails = false);

    /// <summary>Discards retained records only for the supplied registration. Never changes owner state.</summary>
    void Clear(string instanceId, string registrationId);
}
