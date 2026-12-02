namespace Monica.Profiling.MemoryDiagnostics.Models;

/// <summary>
/// Details reported by the runtime for the latest completed garbage collection.
/// </summary>
public sealed class GcDetails
{
    /// <summary>
    /// Index of the completed collection, starting from one.
    /// </summary>
    public long GCIndex { get; init; }

    /// <summary>
    /// Highest generation collected (0, 1, or 2).
    /// </summary>
    public int Generation { get; init; }

    /// <summary>
    /// Is it a compact GC?
    /// </summary>
    public bool WasCompacting { get; init; }

    /// <summary>
    /// Whether it is concurrent GC
    /// </summary>
    public bool WasConcurrent { get; init; }

    /// <summary>
    /// Heap size (bytes)
    /// </summary>
    public long HeapSizeBytes { get; init; }

    /// <summary>
    /// Number of fragmented bytes
    /// </summary>
    public long FragmentedBytes { get; init; }

    /// <summary>
    /// fragmentation percentage
    /// </summary>
    public double FragmentationPercent => HeapSizeBytes > 0
        ? (double) FragmentedBytes / HeapSizeBytes * 100
        : 0;

    /// <summary>
    /// Committed memory (bytes)
    /// </summary>
    public long CommittedBytes { get; init; }

    /// <summary>
    /// Number of bytes promoted (from low generation to high generation)
    /// </summary>
    public long PromotedBytes { get; init; }

    /// <summary>
    /// Fixed number of objects
    /// </summary>
    public long PinnedObjectsCount { get; init; }

    /// <summary>
    /// The number of objects in the queue to be finalized
    /// </summary>
    public long FinalizationPendingCount { get; init; }

    /// <summary>
    /// Longest pause reported for this collection.
    /// </summary>
    public TimeSpan PauseDuration { get; init; }

    /// <summary>
    /// GC time proportion
    /// </summary>
    public double PauseTimePercentage { get; init; }

    /// <summary>
    /// High memory load threshold (bytes)
    /// </summary>
    public long HighMemoryLoadThresholdBytes { get; init; }

    /// <summary>
    /// Current memory load (bytes)
    /// </summary>
    public long MemoryLoadBytes { get; init; }

    /// <summary>
    /// Total available memory (bytes)
    /// </summary>
    public long TotalAvailableMemoryBytes { get; init; }

    /// <summary>
    /// Detailed information for each generation
    /// </summary>
    public IReadOnlyList<GcGenerationDetails> GenerationDetails { get; init; } = [];
}

/// <summary>
/// Details of a single generation
/// </summary>
public sealed class GcGenerationDetails
{
    /// <summary>
    /// Runtime generation index (0, 1, 2, 3 for LOH, 4 for POH).
    /// </summary>
    public int Generation { get; init; }

    /// <summary>
    /// Pre-GC size (bytes)
    /// </summary>
    public long SizeBeforeBytes { get; init; }

    /// <summary>
    /// Post-GC size (bytes)
    /// </summary>
    public long SizeAfterBytes { get; init; }

    /// <summary>
    /// Pre-GC fragmentation (bytes)
    /// </summary>
    public long FragmentationBeforeBytes { get; init; }

    /// <summary>
    /// Post-GC fragmentation (bytes)
    /// </summary>
    public long FragmentationAfterBytes { get; init; }

    /// <summary>
    /// Signed size difference before and after the collection.
    /// </summary>
    public long CollectedBytes => SizeBeforeBytes - SizeAfterBytes;
}
