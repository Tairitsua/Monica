using Monica.Profiling.MemoryDiagnostics.Models;
using Monica.Profiling.UI.MemoryDiagnostics.Support;
using Xunit;

namespace Test.Monica.Profiling.MemoryDiagnostics.Support;

public sealed class HeapCompositionTests
{
    [Theory]
    [InlineData("heap", -200)]
    [InlineData("occupied", -187)]
    [InlineData("gaps", -13)]
    public void SameCollection_ShouldUseUnroundedRatesAndAccumulateAfterMinusBefore(string measure, long delta)
    {
        var heap = new HeapComposition(new GcDetails
        {
            HeapSizeBytes = 4200, FragmentedBytes = 1042, CommittedBytes = 4300,
            GenerationDetails =
            [
                Row(0, 900, 500, 255, 142), Row(1, 500, 700, 50, 150),
                Row(2, 2000, 2000, 700, 700), Row(3, 800, 800, 50, 50), Row(4, 200, 200, 0, 0)
            ]
        });

        var before = Assert.IsType<HeapPhase>(heap.Before);
        Assert.Equal(4400, heap.Scale);
        Assert.Equal(100d * 1042 / 4200 - 100d * 1055 / 4400, heap.PercentagePoints!.Value, 10);
        Assert.DoesNotContain(before.Legend(), item => item.Group == "spare");
        Assert.Equal(100, heap.After.Legend().Single(item => item.Group == "spare").Bytes);
        Assert.Equal(heap.Scale, heap.After.Segments().Sum(item => item.Bytes));
        var steps = HeapChange.Steps(before, heap.After, measure);
        Assert.Equal(0, steps[0].Start);
        Assert.Equal(steps[0].End, steps[1].Start);
        Assert.Equal(0, steps[2].Delta);
        Assert.Equal(delta, steps[^1].End);
    }

    [Fact]
    public void MissingOrInconsistentGenerations_ShouldKeepOnlyReportedHeapTotals()
    {
        foreach (var count in new[] { 0, 3, 5 })
        {
            var heap = new HeapComposition(new GcDetails
            {
                HeapSizeBytes = 8192, FragmentedBytes = 128,
                GenerationDetails = Enumerable.Range(0, count).Select(i => Row(i, 100, 100, 0, 0)).ToArray()
            });

            Assert.Null(heap.Before);
            Assert.Null(heap.PercentagePoints);
            Assert.Empty(heap.After.Rows);
            Assert.Equal(8064, heap.After.Legend().Single(item => item.Group == "live").Bytes);
        }
    }

    [Fact]
    public void EmptyHeap_ShouldLeaveRateUnknownAndRetainTinyChangesInBytes()
    {
        var heap = new HeapComposition(new GcDetails
        {
            HeapSizeBytes = 5, CommittedBytes = 8192,
            GenerationDetails = Enumerable.Range(0, 5).Select(i => Row(i, 0, 1, 0, 0)).ToArray()
        });

        Assert.Null(heap.PercentagePoints);
        Assert.Null(heap.Before!.Total.Rate);
        Assert.Equal(0d, heap.After.Total.Rate);
        Assert.Equal(5, HeapChange.Steps(heap.Before, heap.After, "occupied")[^1].End);
        Assert.Equal(8192, heap.After.Segments().Sum(item => item.Bytes));
    }

    private static GcGenerationDetails Row(int generation, long before, long after, long left, long right) =>
        new()
        {
            Generation = generation,
            SizeBeforeBytes = before,
            SizeAfterBytes = after,
            FragmentationBeforeBytes = left,
            FragmentationAfterBytes = right
        };
}
