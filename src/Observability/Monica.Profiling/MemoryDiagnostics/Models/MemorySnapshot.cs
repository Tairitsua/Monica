using System.Runtime;

namespace Monica.Profiling.MemoryDiagnostics.Models;

/// <summary>
/// An on-demand reading of process memory, GC configuration, and the latest completed collection.
/// </summary>
public sealed class MemorySnapshot
{
    /// <summary>Gets the UTC time when the snapshot was captured.</summary>
    public DateTimeOffset CapturedAt { get; init; }

    /// <summary>Gets the process ID as seen by the runtime in the host PID namespace.</summary>
    public int ProcessId { get; init; }

    /// <summary>Gets the effective large object heap threshold in bytes, or null when the runtime does not report it.</summary>
    public long? LargeObjectThresholdBytes { get; init; }

    /// <summary>Gets the current process working set in bytes.</summary>
    public long WorkingSetBytes { get; init; }

    /// <summary>Gets the estimated managed memory in use, read without inducing a collection.</summary>
    public long TotalManagedMemory { get; init; }

    /// <summary>Gets the process lifetime count for generation 0 collections.</summary>
    public int Gen0Collections { get; init; }

    /// <summary>Gets the process lifetime count for generation 1 collections.</summary>
    public int Gen1Collections { get; init; }

    /// <summary>Gets the process lifetime count for generation 2 collections.</summary>
    public int Gen2Collections { get; init; }

    /// <summary>Gets whether the process uses server GC.</summary>
    public bool IsServerGC { get; init; }

    /// <summary>Gets the current GC latency mode.</summary>
    public GCLatencyMode LatencyMode { get; init; }

    /// <summary>Gets the latest collection reported by the runtime, or null before a collection completes.</summary>
    public GcDetails? LastCollection { get; init; }
}
