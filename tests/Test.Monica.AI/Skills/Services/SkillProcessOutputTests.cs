using Monica.AI.Skills.Services;

namespace Test.Monica.AI.Skills.Services;

public sealed class SkillProcessOutputTests
{
    [Fact]
    public async Task ReadBoundedAsync_AtLimit_ShouldPreserveTextAcrossChunkBoundaries()
    {
        var text = new string('x', 8191) + "\U0001F680" + new string('y', SkillProcessOutput.MAX_CHARS_PER_STREAM - 8193);
        Assert.Equal(text, await SkillProcessOutput.ReadBoundedAsync(new StringReader(text), "stdout",
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("stdout")]
    [InlineData("stderr")]
    public async Task ReadBoundedAsync_WhenUnterminatedLineExceedsLimit_ShouldFailExplicitly(string stream)
    {
        var text = new string('x', SkillProcessOutput.MAX_CHARS_PER_STREAM + 1);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => SkillProcessOutput.ReadBoundedAsync(
            new StringReader(text), stream, TestContext.Current.CancellationToken));
        Assert.Contains(stream, error.Message);
    }

    [Fact]
    public async Task ReadBoundedAsync_WhenCanceled_ShouldPropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SkillProcessOutput.ReadBoundedAsync(new StringReader("ignored"), "stdout", cancellation.Token));
    }
}
