using System.Runtime;
using Monica.Profiling.MemoryDiagnostics.Models;

namespace Monica.Profiling.MemoryDiagnostics.Services;

internal sealed class MemoryDiagnosticsService
{
    private readonly long? _largeObjectThresholdBytes =
        GC.GetConfigurationVariables().TryGetValue("LOHThreshold", out var threshold) && threshold is long bytes && bytes > 0
            ? bytes
            : null;

    public MemorySnapshot CaptureSnapshot()
    {
        var gcInfo = GC.GetGCMemoryInfo();

        return new MemorySnapshot
        {
            ProcessId = Environment.ProcessId,
            LargeObjectThresholdBytes = _largeObjectThresholdBytes,
            WorkingSetBytes = Environment.WorkingSet,
            TotalManagedMemory = GC.GetTotalMemory(forceFullCollection: false),
            Gen0Collections = GC.CollectionCount(0),
            Gen1Collections = GC.CollectionCount(1),
            Gen2Collections = GC.CollectionCount(2),
            IsServerGC = GCSettings.IsServerGC,
            LatencyMode = GCSettings.LatencyMode,
            LastCollection = gcInfo.Index > 0 ? CaptureGcDetails(gcInfo) : null,
            CapturedAt = DateTimeOffset.UtcNow
        };
    }

    private static GcDetails CaptureGcDetails(GCMemoryInfo gcInfo)
    {
        var generations = gcInfo.GenerationInfo;
        var generationDetails = new GcGenerationDetails[generations.Length];
        for (var index = 0; index < generations.Length; index++)
        {
            ref readonly var generation = ref generations[index];
            generationDetails[index] = new GcGenerationDetails
            {
                Generation = index,
                SizeBeforeBytes = generation.SizeBeforeBytes,
                SizeAfterBytes = generation.SizeAfterBytes,
                FragmentationBeforeBytes = generation.FragmentationBeforeBytes,
                FragmentationAfterBytes = generation.FragmentationAfterBytes
            };
        }

        var longestPause = TimeSpan.Zero;
        foreach (var pause in gcInfo.PauseDurations)
        {
            if (pause > longestPause)
            {
                longestPause = pause;
            }
        }

        return new GcDetails
        {
            GCIndex = gcInfo.Index,
            Generation = gcInfo.Generation,
            WasCompacting = gcInfo.Compacted,
            WasConcurrent = gcInfo.Concurrent,
            HeapSizeBytes = gcInfo.HeapSizeBytes,
            FragmentedBytes = gcInfo.FragmentedBytes,
            CommittedBytes = gcInfo.TotalCommittedBytes,
            PromotedBytes = gcInfo.PromotedBytes,
            PinnedObjectsCount = gcInfo.PinnedObjectsCount,
            FinalizationPendingCount = gcInfo.FinalizationPendingCount,
            PauseDuration = longestPause,
            PauseTimePercentage = gcInfo.PauseTimePercentage,
            HighMemoryLoadThresholdBytes = gcInfo.HighMemoryLoadThresholdBytes,
            MemoryLoadBytes = gcInfo.MemoryLoadBytes,
            TotalAvailableMemoryBytes = gcInfo.TotalAvailableMemoryBytes,
            GenerationDetails = Array.AsReadOnly(generationDetails)
        };
    }
}
