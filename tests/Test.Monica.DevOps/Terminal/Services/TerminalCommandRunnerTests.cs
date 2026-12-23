using Monica.DevOps.Terminal.Services.Support;
using Monica.Modules;
using Monica.DevOps.Terminal.Models;
using Monica.Testing.Time;
using Test.Monica.DevOps.Terminal.Support;
using Xunit;

namespace Test.Monica.DevOps.Terminal.Services;

public sealed class TerminalCommandRunnerTests
{
    [Fact]
    public async Task ExecuteAsync_WhenTimeoutAndCallerCancellationMeet_ShouldPreserveTimeoutPrecedenceAfterDrainage()
    {
        var clock = new ControllableTimeProvider(DateTimeOffset.UnixEpoch);
        await using var fixture = new TerminalRuntimeFixture(timeProvider: clock);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var process = fixture.Factory.NextProcess;
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, 5000, ct: cancellation.Token);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(900), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(900));
        cancellation.Cancel();
        await process.KillRequested.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(execution.IsCompleted);
        process.Emit("last timeout output");
        process.Complete();
        var result = await execution;
        Assert.True(result.TimedOut);
        Assert.True(result.Canceled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains(result.Output, line => line.Text == "last timeout output");
        Assert.Contains(result.Output, line => line.Text.Contains("timed out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WhenCommandTimesOutWithAnOpenStream_ShouldFailAfterTheCleanupDeadline()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new ControllableTimeProvider(DateTimeOffset.UnixEpoch);
        await using var fixture = new TerminalRuntimeFixture(timeProvider: clock);
        var process = fixture.Factory.NextProcess;
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, 1, ct: token);
        process.CompleteRootExit();
        process.CompleteOutput();

        clock.Advance(TimeSpan.FromSeconds(1));
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), token);
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.False(execution.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));

        var failure = await Assert.ThrowsAsync<TimeoutException>(() => execution.WaitAsync(TimeSpan.FromSeconds(5), token));
        Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException);
        Assert.Equal(0, process.KillCount);
        Assert.Equal(1, process.DisposeCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCleanupTimesOut_ShouldJoinObserversAndReportAllFailures()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new ControllableTimeProvider(DateTimeOffset.UnixEpoch);
        await using var fixture = new TerminalRuntimeFixture(timeProvider: clock);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var process = fixture.Factory.NextProcess;
        var killFailure = new IOException("Termination failed.");
        process.KillFailure = killFailure;
        var observerFailure = new InvalidOperationException("Observer failed.");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<TerminalOutputLine>();
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, async (line, _) =>
        {
            observed.Add(line);
            if (line.Stream != TerminalOutputStreams.System) return;
            entered.SetResult();
            await release.Task;
            throw observerFailure;
        }, cancellation.Token);
        try
        {
            process.Emit("before cancellation");
            cancellation.Cancel();
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), token);
            clock.Advance(TimeSpan.FromSeconds(30));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(execution.IsCompleted);
            release.SetResult();

            var failure = await Assert.ThrowsAsync<AggregateException>(() => execution.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Contains(killFailure, failure.InnerExceptions);
            Assert.Contains(failure.InnerExceptions, exception => exception is TimeoutException);
            Assert.Contains(observerFailure, failure.InnerExceptions);
            Assert.Equal("before cancellation", observed[0].Text);
            Assert.Equal(TerminalOutputNoticeKind.Canceled, observed[1].GetNotice()!.Kind);
            Assert.Equal(1, process.DisposeCount);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ExecuteAsync_WhenObserverFailsLate_ShouldJoinObserverAndDisposeAfterExitAndBothEofs()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var process = fixture.Factory.NextProcess;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            throw new InvalidOperationException("late observer failure");
        }, TestContext.Current.CancellationToken);
        try
        {
            process.Emit("last output");
            await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
            process.CompleteRootExit();
            process.CompleteOutput();
            Assert.False(execution.IsCompleted);
            process.CompleteError();
            Assert.False(execution.IsCompleted);
            Assert.Equal(0, process.DisposeCount);
            release.TrySetResult();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => execution);
            Assert.Equal("late observer failure", failure.Message);
            Assert.Equal(1, process.DisposeCount);
        }
        finally { release.TrySetResult(); process.Complete(); }
    }

    [Fact]
    public async Task ExecuteAsync_WhenSynchronousObserverThrows_ShouldKeepDrainingLaterFramesAndObserveFailure()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var process = fixture.Factory.NextProcess;
        var observed = new List<string>();
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, (line, _) =>
        {
            observed.Add(line.Text);
            throw new InvalidOperationException("synchronous observer failure");
        }, TestContext.Current.CancellationToken);
        process.Emit("first");
        process.Emit("second", TerminalOutputStreams.Stderr);
        process.Complete();
        await Assert.ThrowsAsync<InvalidOperationException>(() => execution);
        Assert.Equal(new[] { "first", "second" }, observed);
        Assert.Equal(1, process.DisposeCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCanceled_ShouldWaitForRootBothEofsAndObserverBeforeReturning()
    {
        await using var fixture = new TerminalRuntimeFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var process = fixture.Factory.NextProcess;
        var observerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, async (line, _) =>
        {
            if (line.Stream != TerminalOutputStreams.Stdout) return;
            observerEntered.TrySetResult();
            await release.Task;
        }, cancellation.Token);
        try
        {
            process.Emit("before cancellation");
            await observerEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            cancellation.Cancel();
            await process.KillRequested.WaitAsync(TestContext.Current.CancellationToken);
            Assert.False(execution.IsCompleted);
            process.CompleteRootExit();
            process.Emit("late captured line", TerminalOutputStreams.Stderr);
            process.CompleteOutput();
            Assert.False(execution.IsCompleted);
            process.CompleteError();
            Assert.False(execution.IsCompleted);
            release.TrySetResult();
            var result = await execution;
            Assert.True(result.Canceled);
            Assert.False(result.TimedOut);
            Assert.Equal(-1, result.ExitCode);
            Assert.Contains(result.Output, line => line.Text == "late captured line");
            Assert.Contains(result.Output, line => line.Text == "Command canceled.");
            Assert.Equal(1, process.DisposeCount);
        }
        finally { release.TrySetResult(); process.Complete(); }
    }

    [Fact]
    public async Task ExecuteAsync_WhenKillFails_ShouldRetainProcessUntilActualExitAndReportFailure()
    {
        await using var fixture = new TerminalRuntimeFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var process = fixture.Factory.NextProcess;
        process.KillFailure = new InvalidOperationException("kill denied");
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, ct: cancellation.Token);
        cancellation.Cancel();
        await process.KillRequested.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(execution.IsCompleted);
        Assert.Equal(0, process.DisposeCount);
        process.Complete();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => execution);
        Assert.Equal("kill denied", failure.Message);
        Assert.Equal(1, process.DisposeCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenReaderInitializationFails_ShouldKillAndJoinStartedProcess()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var process = fixture.Factory.NextProcess;
        process.ReadFailure = new InvalidOperationException("reader failed");
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, ct: TestContext.Current.CancellationToken);
        await process.KillRequested.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(execution.IsCompleted);
        process.Complete();
        await Assert.ThrowsAsync<InvalidOperationException>(() => execution);
        Assert.Equal(1, process.DisposeCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOutputEnds_ShouldPreserveFramesAndUseRealFreshShellConfiguration()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var process = fixture.Factory.NextProcess;
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, ct: TestContext.Current.CancellationToken);
        process.Emit("");
        process.Emit("  whitespace  ");
        process.Emit("error stream", TerminalOutputStreams.Stderr);
        process.Complete(7);
        var result = await execution;
        Assert.Equal(7, result.ExitCode);
        Assert.Equal(new[] { "", "  whitespace  ", "error stream" }, result.Output.Select(line => line.Text));
        var info = Assert.IsType<System.Diagnostics.ProcessStartInfo>(process.StartInfo);
        Assert.Equal(fixture.Root, info.WorkingDirectory);
        Assert.Equal(fixture.Detector.Detect().ShellPath, info.FileName);
        Assert.Equal("harmless", info.ArgumentList.Last());
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.False(info.RedirectStandardInput);
        Assert.True(info.CreateNoWindow);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ExecuteAsync_WhenOutputExceedsLimit_ShouldRetainExactTail(int limit)
    {
        await using var fixture = new TerminalRuntimeFixture(new ModuleTerminalOption { MaxOutputLines = limit });
        var process = fixture.Factory.NextProcess;
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, ct: TestContext.Current.CancellationToken);
        for (var i = 0; i < 10000; i++) process.Emit(i.ToString(), i % 2 == 0 ? "stdout" : "stderr");
        process.Complete();
        var output = (await execution).Output;
        Assert.Equal(limit, output.Count);
        if (limit == 0) return;
        Assert.Equal(10001L - limit, output[0].GetNotice()!.Count);
        if (limit == 3)
        {
            Assert.Equal(("stdout", "9998"), (output[1].Stream, output[1].Text));
            Assert.Equal(("stderr", "9999"), (output[2].Stream, output[2].Text));
        }
    }

    [Fact]
    public void Add_WhenTextBudgetIsFull_ShouldEvictBeforeTakingASnapshot()
    {
        var buffer = new TerminalOutputBuffer(2000);
        var line = new TerminalOutputLine { Text = new string('x', 256 * 1024) };
        for (var i = 0; i < 12; i++) buffer.Add(line);
        Assert.Equal(4, buffer.RemovedLines);
        Assert.Equal(9, buffer.Snapshot(TerminalOutputNoticeKind.ResultTruncated).Count());
    }

    [Fact]
    public async Task ReadLinesAsync_WhenLineCrossesBuffers_ShouldPreserveBoundariesAndRejectOversizeInput()
    {
        var text = new string('a', 4095);
        List<string> lines = [];
        await SystemTerminalProcess.ReadLinesAsync(new StringReader(text + "\r\n\rB\n\nlast"), lines.Add);
        Assert.Equal(new[] { text, "", "B", "", "last" }, lines);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SystemTerminalProcess.ReadLinesAsync(new StringReader(new string('x', 256 * 1024 + 1)), lines.Add));
        Assert.Equal(5, lines.Count);
    }

    [Fact]
    public async Task ExecuteAsync_WhenObserverFallsBehind_ShouldFailAndDrainOnlyAcceptedOutput()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new TerminalRuntimeFixture();
        var process = fixture.Factory.NextProcess;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<char>();
        var execution = fixture.Runner.ExecuteAsync("harmless", fixture.Root, null, async (line, _) =>
        {
            received.Add(line.Text[0]);
            entered.TrySetResult();
            await release.Task;
        }, ct);
        try
        {
            process.Emit(new string('a', 256 * 1024));
            await entered.Task.WaitAsync(ct);
            for (var i = 1; i < 10; i++) process.Emit(new string((char)('a' + i), 256 * 1024));
            await process.KillRequested.WaitAsync(TimeSpan.FromSeconds(5), ct);
            process.Complete();
            Assert.False(execution.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            process.Complete();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => execution);
        Assert.Equal("abcdefgh", new string([.. received]));
    }
}
