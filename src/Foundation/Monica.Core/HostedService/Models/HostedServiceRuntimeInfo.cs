using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Models;

namespace Monica.Core.HostedService.Models;

/// <summary>Current lifecycle and heartbeat facts for a single hosted service. The service owns this object for life.</summary>
/// <param name="serviceName">Display name of the service.</param>
/// <param name="serviceType">Concrete implementation.</param>
/// <param name="serviceKey">Optional registration key.</param>
/// <param name="groupId">Optional module group.</param>
public sealed class HostedServiceRuntimeInfo(string serviceName, Type serviceType, string? serviceKey = null, string? groupId = null)
{
    private readonly Lock _gate = new();
    private HostedServiceState _state;
    private DateTime _changedAt = DateTime.UtcNow;
    private string? _reason;
    private DateTime? _heartbeat;

    /// <summary>Unique registration ID used by structured service logs.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    /// <summary>Display name shared by registrations of the same service.</summary>
    public string ServiceName { get; } = serviceName;
    /// <summary>Concrete service implementation.</summary>
    public Type ServiceType { get; } = serviceType;
    /// <summary>Optional registration key.</summary>
    public string? ServiceKey { get; } = serviceKey;
    /// <summary>Optional group for diagnostics.</summary>
    public string? GroupId { get; } = groupId;
    /// <summary>Static placement assigned before host startup.</summary>
    public string? RoleId { get; internal set; }
    /// <summary>UTC registration time.</summary>
    public DateTime RegisteredAt { get; } = DateTime.UtcNow;
    /// <summary>Latest lifecycle state, independent of log filters and retained evidence.</summary>
    public HostedServiceState CurrentState { get { lock (_gate) return _state; } }
    /// <summary>UTC time of the last state transition.</summary>
    public DateTime StateChangedAt { get { lock (_gate) return _changedAt; } }
    /// <summary>Current degraded or faulted reason, cleared on recovery.</summary>
    public string? CurrentFailure { get { lock (_gate) return _reason; } }
    /// <summary>UTC time when startup began.</summary>
    public DateTime? StartedAt { get; set; }
    /// <summary>UTC time when graceful shutdown completed.</summary>
    public DateTime? StoppedAt { get; set; }
    /// <summary>Whether the service is running or executing work.</summary>
    public bool IsHealthy => (CurrentState is HostedServiceState.Running or HostedServiceState.Executing) && IsHeartbeatHealthy;
    /// <summary>Whether the service reported degraded operation.</summary>
    public bool IsDegraded => CurrentState == HostedServiceState.Degraded;
    /// <summary>Whether the service faulted.</summary>
    public bool IsFaulted => CurrentState == HostedServiceState.Faulted;
    /// <summary>Latest UTC heartbeat. This does not prove work is advancing.</summary>
    public DateTime? LastHeartbeat { get { lock (_gate) return _heartbeat; } set { lock (_gate) _heartbeat = value; } }
    /// <summary>Heartbeat cadence. Null and nonpositive intervals disable monitoring.</summary>
    public TimeSpan? HeartbeatInterval { get; init; }
    /// <summary>Whether heartbeat monitoring is enabled.</summary>
    public bool IsHeartbeatEnabled => HeartbeatInterval > TimeSpan.Zero;
    /// <summary>True when disabled or when less than two intervals have elapsed since startup or the latest pulse.</summary>
    public bool IsHeartbeatHealthy => HeartbeatInterval is not { } interval || interval <= TimeSpan.Zero ||
        (LastHeartbeat ?? StartedAt) is not { } last || DateTime.UtcNow - last < interval * 2;
    /// <summary>Elapsed time since startup, null before startup or after shutdown.</summary>
    public TimeSpan? Uptime => StartedAt is { } started && StoppedAt is null ? DateTime.UtcNow - started : null;

    internal event Action<HostedServiceState, HostedServiceState, bool>? StateChanged;

    internal void Record(ILogger logger, string message, HostedServiceState? state, Exception? exception = null, LogLevel? level = null)
    {
        if (state is { } next)
        {
            HostedServiceState previous;
            lock (_gate)
            {
                previous = _state;
                _state = next;
                if (next != previous) _changedAt = DateTime.UtcNow;
                _reason = next is HostedServiceState.Faulted or HostedServiceState.Degraded ? message : null;
            }
            if (next != previous) StateChanged?.Invoke(previous, next, exception is not null);
        }

        level ??= exception is not null ? LogLevel.Error : state switch
        {
            HostedServiceState.Faulted => LogLevel.Error,
            HostedServiceState.Degraded => LogLevel.Warning,
            HostedServiceState.Starting or HostedServiceState.NotStarted => LogLevel.Debug,
            _ => LogLevel.Information
        };
        logger.Log(level.Value, exception, "{ServiceName} ({InstanceId}) {State} {Message}", ServiceName, InstanceId, state, message);
    }

    internal RuntimeResource Capture()
    {
        lock (_gate)
        {
            var health = _state switch
            {
                HostedServiceState.NotStarted or HostedServiceState.Starting => RuntimeResourceHealth.Initializing,
                HostedServiceState.Executing or HostedServiceState.Running => RuntimeResourceHealth.Healthy,
                HostedServiceState.Degraded or HostedServiceState.WaitingDependency => RuntimeResourceHealth.Degraded,
                HostedServiceState.Faulted => RuntimeResourceHealth.Unhealthy,
                _ => RuntimeResourceHealth.Unknown
            };
            var overdue = health == RuntimeResourceHealth.Healthy && !IsHeartbeatHealthy;
            return new(InstanceId, InstanceId, ServiceName, ServiceType, GroupId, RoleId, _state.ToString(),
                overdue ? RuntimeResourceHealth.Degraded : health, RegisteredAt, _changedAt,
                overdue ? "Heartbeat overdue." : _reason, ServiceKey) { LastHeartbeatAt = _heartbeat, Kind = "HostedService" };
        }
    }
}
