using Microsoft.Extensions.Logging;
using Monica.DevOps.Terminal.Models;
using Monica.DevOps.Terminal.Services;
using Monica.Modules;
using Monica.Testing.Time;
using Test.Monica.DevOps.Terminal.Support;
using Xunit;

namespace Test.Monica.DevOps.Terminal.Services;

public sealed class TerminalSessionServiceTests
{
    [Fact]
    public async Task GetSessions_WhenOwnerIsUnknown_ShouldPreserveMissingSessionAndRetirementBehavior()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var sessions = fixture.SessionService;
        Assert.Throws<ArgumentException>(() => sessions.GetSessions(" "));
        Assert.Empty(sessions.GetSessions("owner"));
        Assert.Throws<KeyNotFoundException>(() => sessions.GetSession("owner", "missing"));
        Assert.Null(await sessions.WaitForCommandCompletionAsync("owner", "missing", "command", TestContext.Current.CancellationToken));
        await sessions.CloseSessionAsync("owner", "missing");

        await sessions.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => sessions.GetSessions("unknown"));
        Assert.Throws<ObjectDisposedException>(() => fixture.CreateSession("unknown"));
    }

    [Fact]
    public async Task CreateSession_WhenFirstSessionsAreConcurrent_ShouldShareOwnerAndNumbering()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<TerminalSessionSnapshot> CreateAsync(string owner)
        {
            await start.Task;
            return fixture.CreateSession(owner);
        }

        var creating = Task.WhenAll(CreateAsync("owner"), CreateAsync(" owner "));
        start.SetResult();
        var created = await creating;

        Assert.Equal(new[] { "Terminal 1", "Terminal 2" }, created.Select(session => session.Name).Order());
        var visible = fixture.SessionService.GetSessions("owner");
        Assert.Equal(created.Select(session => session.Id).Order(), visible.Select(session => session.Id).Order());
    }

    [Fact]
    public async Task StartCommand_WhenFailureLoggerReentersRetirementAndThrows_ShouldJoinFinalProducerAndObserveBothFailures()
    {
        var logger = new ControlledTerminalLogger();
        var fixture = new TerminalRuntimeFixture(logger: logger);
        Task? retirement = null;
        Task? repeatedRetirement = null;
        var wasRunningDuringLogging = false;
        var retirementWasPendingDuringLogging = false;
        var loggerReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = fixture.CreateSession();
        var process = fixture.Factory.NextProcess;
        process.StartFailure = new InvalidOperationException("controlled execution failure");
        logger.OnLog = () =>
        {
            wasRunningDuringLogging = fixture.SessionService.GetSession("owner", session.Id).IsRunning;
            retirement = fixture.SessionService.DisposeAsync().AsTask();
            repeatedRetirement = fixture.SessionService.DisposeAsync().AsTask();
            retirementWasPendingDuringLogging = !retirement.IsCompleted;
            loggerReached.TrySetResult();
            throw new IOException("controlled logger failure");
        };
        try
        {
            var acceptance = fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "harmless" });
            Assert.NotEmpty(acceptance.CommandId);
            // Even start failure joins the runner's asynchronous output consumer before failure logging.
            await loggerReached.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(wasRunningDuringLogging);
            Assert.True(retirementWasPendingDuringLogging);
            Assert.Same(retirement, repeatedRetirement);
            var failure = await Assert.ThrowsAsync<AggregateException>(() => retirement!);
            var failures = failure.Flatten().InnerExceptions;
            Assert.Contains(failures, exception => exception.Message == "controlled execution failure");
            Assert.Contains(failures, exception => exception.Message == "controlled logger failure");
            Assert.Equal(1, logger.Calls);
            Assert.Equal(1, process.DisposeCount);
        }
        finally
        {
            process.Complete();
            try { await fixture.DisposeAsync(); }
            catch (AggregateException) when (retirement is { IsFaulted: true }) { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteCommandAsync_WhenInitialObserverFails_ShouldReleaseAdmissionAndAllowNextCommand(bool asynchronously)
    {
        await using var fixture = new TerminalRuntimeFixture();
        var session = fixture.CreateSession();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = fixture.SessionService.ExecuteCommandAsync("owner", session.Id,
            new() { Command = "harmless" }, async (_, _) =>
            {
                if (asynchronously) await release.Task;
                throw new InvalidOperationException("input observer failed");
            }, TestContext.Current.CancellationToken);
        if (asynchronously) Assert.True(fixture.SessionService.GetSession("owner", session.Id).IsRunning);
        release.TrySetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => execution);
        var failed = fixture.SessionService.GetSession("owner", session.Id);
        Assert.False(failed.IsRunning);
        Assert.Equal("input observer failed", failed.LastExecutionFailure!.Message);
        Assert.Equal(new[] { "harmless" }, failed.History);
        Assert.Empty(fixture.Factory.Processes);
        var next = await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: TestContext.Current.CancellationToken);
        Assert.Equal(0, next.ExitCode);
        Assert.Null(fixture.SessionService.GetSession("owner", session.Id).LastExecutionFailure);
    }

    [Fact]
    public async Task CancelCommandAsync_WhenProcessHasNotDrained_ShouldKeepAdmissionAndRejectStaleCommand()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var session = fixture.CreateSession();
        var process = fixture.Factory.NextProcess;
        var acceptance = fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "first" });
        var canceled = await fixture.SessionService.CancelCommandAsync("owner", session.Id, acceptance.CommandId);
        Assert.True(canceled.IsRunning);
        Assert.True(canceled.ActiveCommand!.CancellationRequested);
        await process.KillRequested.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "second" }));
        process.CompleteRootExit();
        process.CompleteOutput();
        Assert.True(fixture.SessionService.GetSession("owner", session.Id).IsRunning);
        process.CompleteError();
        var complete = await fixture.WaitForIdleAsync("owner", session.Id, TestContext.Current.CancellationToken);
        Assert.True(complete.LastResult!.Canceled);
        var secondProcess = fixture.Factory.NextProcess;
        var second = fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "second" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SessionService.CancelCommandAsync("owner", session.Id, acceptance.CommandId));
        Assert.NotEqual(acceptance.CommandId, second.CommandId);
        Assert.Equal(0, secondProcess.KillCount);
        secondProcess.Complete();
    }

    [Fact]
    public async Task CancelCommandAsync_WhenCleanupTimesOut_ShouldKeepPreviousResultAndReleaseAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new ControllableTimeProvider(DateTimeOffset.UnixEpoch);
        await using var fixture = new TerminalRuntimeFixture(timeProvider: clock);
        var sessions = fixture.SessionService;
        var session = fixture.CreateSession();
        await sessions.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: token);
        var process = fixture.Factory.NextProcess;
        var command = sessions.StartCommand("owner", session.Id, new() { Command = "harmless" });

        await sessions.CancelCommandAsync("owner", session.Id, command.CommandId);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), token);
        process.CompleteRootExit();
        Assert.True(sessions.GetSession("owner", session.Id).IsRunning);
        clock.Advance(TimeSpan.FromSeconds(30));

        var failed = await fixture.WaitForIdleAsync("owner", session.Id, token);
        Assert.Equal(command.CommandId, failed.LastExecutionFailure!.CommandId);
        Assert.Equal("cd .", failed.LastResult!.Command);
        Assert.Equal(1, process.DisposeCount);
        var next = await sessions.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: token);
        Assert.Equal(0, next.ExitCode);
        Assert.Null(sessions.GetSession("owner", session.Id).LastExecutionFailure);
    }

    [Fact]
    public async Task DisposeAsync_WhenProcessCleanupTimesOut_ShouldReportRetirementFailure()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new ControllableTimeProvider(DateTimeOffset.UnixEpoch);
        var fixture = new TerminalRuntimeFixture(timeProvider: clock);
        var session = fixture.CreateSession();
        var process = fixture.Factory.NextProcess;
        Task? retirement = null;
        try
        {
            fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "harmless" });
            retirement = fixture.SessionService.DisposeAsync().AsTask();
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(30), token);
            Assert.False(retirement.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(30));

            var failure = await Assert.ThrowsAsync<AggregateException>(() => retirement.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.IsType<TimeoutException>(Assert.Single(failure.InnerExceptions));
            Assert.Equal(1, process.DisposeCount);
        }
        finally
        {
            try { await fixture.DisposeAsync(); }
            catch (AggregateException) when (retirement is { IsFaulted: true }) { }
        }
    }

    [Fact]
    public async Task CancelCommandAsync_WhenTokenCallbackRemainsPending_ShouldJoinRequestBeforeReleasingCtsAndAdmission()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var session = fixture.CreateSession();
        var process = fixture.Factory.NextProcess;
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        CancellationTokenRegistration registration = default;
        var execution = fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "harmless" }, (line, token) =>
        {
            if (line.Stream == TerminalOutputStreams.Input)
            {
                registration = token.Register(() => { callbackEntered.TrySetResult(); release.Wait(TestContext.Current.CancellationToken); });
                registered.TrySetResult();
            }
            return ValueTask.CompletedTask;
        }, TestContext.Current.CancellationToken);
        try
        {
            await registered.Task.WaitAsync(TestContext.Current.CancellationToken);
            var commandId = fixture.SessionService.GetSession("owner", session.Id).ActiveCommand!.CommandId;
            var request = fixture.SessionService.CancelCommandAsync("owner", session.Id, commandId);
            await callbackEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            process.Complete();
            Assert.False(request.IsCompleted);
            Assert.False(execution.IsCompleted);
            Assert.True(fixture.SessionService.GetSession("owner", session.Id).IsRunning);
            release.Set();
            await request;
            await execution;
            Assert.False(fixture.SessionService.GetSession("owner", session.Id).IsRunning);
        }
        finally { release.Set(); process.Complete(); registration.Dispose(); }
    }

    [Fact]
    public async Task GetSession_WhenLaterCommandOrCallerMutatesResult_ShouldRetainDetachedPriorCompletion()
    {
        await using var fixture = new TerminalRuntimeFixture();
        var session = fixture.CreateSession();
        var result = await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: TestContext.Current.CancellationToken);
        var retained = fixture.SessionService.GetSession("owner", session.Id);
        result.Output.Clear();
        result.Command = "caller mutation";
        var process = fixture.Factory.NextProcess;
        fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "next" });
        var running = fixture.SessionService.GetSession("owner", session.Id);
        Assert.True(running.IsRunning);
        Assert.Equal("cd .", running.LastResult!.Command);
        Assert.Single(running.LastResult.Output);
        Assert.False(retained.IsRunning);
        Assert.Equal(new[] { "cd ." }, retained.History);
        process.Complete();
    }

    [Fact]
    public async Task ExecuteCommandAsync_WhenRetentionIsDisabled_ShouldNotRetainBuiltInOutput()
    {
        await using var fixture = new TerminalRuntimeFixture(new ModuleTerminalOption { MaxOutputLines = 0 });
        var session = fixture.CreateSession();
        var result = await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." },
            ct: TestContext.Current.CancellationToken);
        Assert.Empty(result.Output);
        Assert.Empty(fixture.SessionService.GetSession("owner", session.Id).Output);
    }

    [Fact]
    public async Task ClearOutput_WhenCdAndHistoryRetained_ShouldClearOnlyTranscriptResultAndFailure()
    {
        await using var fixture = new TerminalRuntimeFixture(new ModuleTerminalOption { MaxHistoryEntries = 2, MaxOutputLines = 2 });
        var session = fixture.CreateSession();
        var child = Path.Combine(fixture.Root, "child");
        Directory.CreateDirectory(child);
        await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd child" }, ct: TestContext.Current.CancellationToken);
        await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: TestContext.Current.CancellationToken);
        await fixture.SessionService.ExecuteCommandAsync("owner", session.Id, new() { Command = "cd ." }, ct: TestContext.Current.CancellationToken);
        var retained = fixture.SessionService.GetSession("owner", session.Id);
        Assert.Equal(child, retained.WorkingDirectory);
        Assert.Equal(new[] { "cd .", "cd ." }, retained.History);
        Assert.Equal(2, retained.Output.Length);
        Assert.Equal(5L, retained.RemovedOutputLines);
        Assert.Equal("Session output truncated. Removed 5 earlier line(s).", retained.Output[0].Text);
        fixture.SessionService.ClearOutput("owner", session.Id);
        var cleared = fixture.SessionService.GetSession("owner", session.Id);
        Assert.Equal(child, cleared.WorkingDirectory);
        Assert.Equal(retained.History.ToArray(), cleared.History.ToArray());
        Assert.Empty(cleared.Output);
        Assert.Equal(0L, cleared.RemovedOutputLines);
        Assert.Null(cleared.LastResult);
        Assert.Null(cleared.LastExecutionFailure);
        Assert.Equal(2, retained.Output.Length);
    }

    [Fact]
    public async Task StartCommand_WhenOverrideExceedsHostLimit_ShouldExposeCapturedTimingAndRejectConcurrentClear()
    {
        await using var fixture = new TerminalRuntimeFixture(new ModuleTerminalOption
        {
            DefaultTimeoutSeconds = 15, MaxTimeoutSeconds = 45, MaxOutputLines = 24, MaxHistoryEntries = 6
        });
        var environment = fixture.SessionService.GetEnvironment();
        Assert.Equal(15, environment.DefaultTimeoutSeconds);
        Assert.Equal(45, environment.MaxTimeoutSeconds);
        Assert.Equal(24, environment.MaxOutputLines);
        Assert.Equal(6, environment.MaxHistoryEntries);

        var session = fixture.CreateSession();
        var process = fixture.Factory.NextProcess;
        var before = DateTimeOffset.UtcNow;
        var admission = fixture.SessionService.StartCommand("owner", session.Id, new() { Command = "probe", TimeoutSeconds = 60 });
        await process.Started.WaitAsync(TestContext.Current.CancellationToken);

        var active = Assert.IsType<TerminalActiveCommandSnapshot>(admission.Session.ActiveCommand);
        Assert.Equal(admission.CommandId, active.CommandId);
        Assert.InRange(active.StartedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(45, active.EffectiveTimeoutSeconds);
        Assert.Throws<InvalidOperationException>(() => fixture.SessionService.ClearOutput("owner", session.Id));
        Assert.Equal(active, fixture.SessionService.GetSession("owner", session.Id).ActiveCommand);
        process.Complete();
    }

    private sealed class ControlledTerminalLogger : ILogger<TerminalSessionService>
    {
        public Action OnLog { get; set; } = () => { };
        public int Calls { get; private set; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Calls++;
            OnLog();
        }
    }
}
