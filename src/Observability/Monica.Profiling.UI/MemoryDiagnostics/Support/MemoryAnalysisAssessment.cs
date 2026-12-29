using Monica.Profiling.MemoryDiagnostics.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Profiling.UI.MemoryDiagnostics.Support;

internal enum HostMemoryStanding
{
    Unreported,
    Headroom,
    Approaching,
    Breached
}

internal sealed class MemoryAnalysisAssessment(MemorySnapshot snapshot)
{
    private const long MIB = 1024 * 1024;
    private const double FRAGMENTATION_PERCENT = 20;
    private const long HEAP_FRAGMENTATION_FLOOR = 16 * MIB;
    private const long GENERATION_FRAGMENTATION_FLOOR = 8 * MIB;
    private const double APPROACHING_THRESHOLD_SHARE = 0.85;
    private const double PAUSE_MILLISECONDS = 100;
    private const double PAUSE_SHARE_PERCENT = 5;
    private const int FINALIZER_COUNT = 100;
    private const int PINNED_COUNT = 50;

    public GcDetails? Collection { get; } = snapshot.LastCollection;
    public IReadOnlyList<GcGenerationDetails> Generations => Collection?.GenerationDetails ?? [];

    public long ProcessScale => Math.Max(
        Math.Max(snapshot.WorkingSetBytes, snapshot.TotalManagedMemory),
        Math.Max(Collection?.HeapSizeBytes ?? 0, Collection?.CommittedBytes ?? 0));

    public long GenerationScale => Generations.Count == 0
        ? 0 : Generations.Max(row => Math.Max(row.SizeBeforeBytes, row.SizeAfterBytes));

    public GcGenerationDetails? MostFragmented => Generations
        .Where(row => row.FragmentationAfterBytes > 0)
        .MaxBy(row => row.FragmentationAfterBytes);

    public HostMemoryStanding HostStanding => Collection switch
    {
        not { TotalAvailableMemoryBytes: > 0, HighMemoryLoadThresholdBytes: > 0 } => HostMemoryStanding.Unreported,
        var gc when gc.MemoryLoadBytes >= gc.HighMemoryLoadThresholdBytes => HostMemoryStanding.Breached,
        var gc when gc.MemoryLoadBytes >= gc.HighMemoryLoadThresholdBytes * APPROACHING_THRESHOLD_SHARE => HostMemoryStanding.Approaching,
        _ => HostMemoryStanding.Headroom
    };

    public MoVisualRole HostRole => HostStanding switch
    {
        HostMemoryStanding.Breached => MoVisualRole.Error,
        HostMemoryStanding.Approaching => MoVisualRole.Warning,
        HostMemoryStanding.Headroom => MoVisualRole.Success,
        _ => MoVisualRole.Neutral
    };

    public bool ElevatedFragmentation => Collection is
        { FragmentationPercent: >= FRAGMENTATION_PERCENT, FragmentedBytes: >= HEAP_FRAGMENTATION_FLOOR };

    public bool ElevatedPause => Collection is { } gc
        && (gc.PauseDuration.TotalMilliseconds >= PAUSE_MILLISECONDS || gc.PauseTimePercentage >= PAUSE_SHARE_PERCENT);

    public bool ElevatedFinalizers => Collection is { FinalizationPendingCount: >= FINALIZER_COUNT };

    public bool NoteworthyPinned => Collection is { PinnedObjectsCount: >= PINNED_COUNT };

    public bool NeedsAttention => HostStanding == HostMemoryStanding.Approaching
        || ElevatedFragmentation || ElevatedPause || ElevatedFinalizers;

    public static bool IsTargeted(GcDetails collection, GcGenerationDetails generation) =>
        generation.Generation <= collection.Generation || collection.Generation == 2 && generation.Generation is 3 or 4;

    public static bool IsFragmented(GcGenerationDetails generation) =>
        IsFragmented(generation.FragmentationAfterBytes, generation.SizeAfterBytes);

    public static bool IsFragmented(long gaps, long size) =>
        size > 0 && gaps >= GENERATION_FRAGMENTATION_FLOOR && gaps / (double)size * 100d >= FRAGMENTATION_PERCENT;

    public static string GenerationTarget(int generation) => generation switch
    {
        3 => "loh",
        4 => "poh",
        _ => FormattableString.Invariant($"gen-{generation}")
    };

    public static MoVisualRole MovementRole(long decrease) => decrease switch
    {
        > 0 => MoVisualRole.Success,
        < 0 => MoVisualRole.Third,
        _ => MoVisualRole.Neutral
    };
}
