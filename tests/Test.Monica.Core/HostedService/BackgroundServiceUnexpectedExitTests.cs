using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Execution;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Core.ObservableInstance.Services;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.HostedService;

/// <summary>
/// Covers how a hosted service without a role binding reports the end of its background loop
/// while the host is not stopping, and what stays quiet during a graceful stop.
/// </summary>
public sealed class BackgroundServiceUnexpectedExitTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HEARTBEAT = TimeSpan.FromMilliseconds(20);

    // A live heartbeat ticks about fifteen times inside this window, well past the 2x-interval
    // health threshold, so an observer can tell a stopped heartbeat from a delayed tick.
    private static readonly TimeSpan HEARTBEAT_OBSERVATION_WINDOW = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task ExecuteBackgroundAsync_WhenCancelledByAnUnrelatedTokenWithoutARole_ShouldFaultAndStopHeartbeat()
    {
        await using var provider = CreateProvider();
        var logs = new ConcurrentQueue<LogEntry>();
        var ticks = 0;
        using var service = new ProbeBackgroundService(
            static (_, _) => WaitForOwnTimeoutAsync(),
            logs,
            () => Interlocked.Increment(ref ticks),
            provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        await service.ExecuteTask!.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

        var ticksAtExit = Volatile.Read(ref ticks);
        await Task.Delay(HEARTBEAT_OBSERVATION_WINDOW, TestContext.Current.CancellationToken);

        service.RuntimeInfo.CurrentState.Should().Be(HostedServiceState.Faulted);
        Volatile.Read(ref ticks).Should().Be(ticksAtExit, "the heartbeat must stop once the loop has ended");
        logs.Should().Contain(entry => entry.Level == LogLevel.Error && entry.Exception is OperationCanceledException);
    }

    [Fact]
    public async Task ExecuteBackgroundAsync_WhenItThrowsWithoutARole_ShouldFaultAndStopHeartbeat()
    {
        await using var provider = CreateProvider();
        var logs = new ConcurrentQueue<LogEntry>();
        var ticks = 0;
        using var service = new ProbeBackgroundService(
            static async (_, _) =>
            {
                await Task.Yield();
                throw new InvalidOperationException("background diagnostic fixture");
            },
            logs,
            () => Interlocked.Increment(ref ticks),
            provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        await service.ExecuteTask!.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

        var ticksAtExit = Volatile.Read(ref ticks);
        await Task.Delay(HEARTBEAT_OBSERVATION_WINDOW, TestContext.Current.CancellationToken);

        service.RuntimeInfo.CurrentState.Should().Be(HostedServiceState.Faulted);
        Volatile.Read(ref ticks).Should().Be(ticksAtExit, "the heartbeat must stop once the loop has ended");
        logs.Should().Contain(entry => entry.Level == LogLevel.Error && entry.Exception is InvalidOperationException);
    }

    // Finite startup services report their own outcome and then return; a normal return is deliberately not
    // interpreted as a failure, because the base class cannot tell such a service from a loop that ended early.
    [Fact]
    public async Task ExecuteBackgroundAsync_WhenAFiniteLoopCompletesBeforeShutdown_ShouldKeepItsRecordedFinalState()
    {
        await using var provider = CreateProvider();
        var logs = new ConcurrentQueue<LogEntry>();
        using var service = new ProbeBackgroundService(
            static (self, _) =>
            {
                self.RecordStartupBatchCompleted();
                return Task.CompletedTask;
            },
            logs,
            static () => { },
            provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        await service.ExecuteTask!.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

        service.RuntimeInfo.CurrentState.Should().Be(HostedServiceState.Running);
        logs.Should().NotContain(entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ExecuteBackgroundAsync_WhenCancelledByTheStoppingToken_ShouldEndQuietly()
    {
        await using var provider = CreateProvider();
        var logs = new ConcurrentQueue<LogEntry>();
        var ticks = 0;
        using var service = new ProbeBackgroundService(
            static (_, stoppingToken) => Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken),
            logs,
            () => Interlocked.Increment(ref ticks),
            provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Volatile.Read(ref ticks) > 0);

        await service.StopAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

        service.RuntimeInfo.CurrentState.Should().Be(HostedServiceState.Stopped);
        service.RuntimeInfo.StateHistory.Should().NotContain(transition => transition.CurrentState == HostedServiceState.Faulted);
        logs.Should().NotContain(entry => entry.Level >= LogLevel.Error);
    }

    // The stopping token is cancelled only by BackgroundService.StopAsync, after the stop hooks ran.
    // A cancellation the service's own hook causes is still a graceful stop, not a loop failure.
    [Fact]
    public async Task StopAsync_WhenTheStoppingHookCancelsTheLoopToken_ShouldEndQuietly()
    {
        await using var provider = CreateProvider();
        var logs = new ConcurrentQueue<LogEntry>();
        var ticks = 0;
        using var service = new StopHookCancelsLoopService(
            logs,
            () => Interlocked.Increment(ref ticks),
            provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => Volatile.Read(ref ticks) > 0);

        await service.StopAsync(CancellationToken.None).WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

        service.RuntimeInfo.CurrentState.Should().Be(HostedServiceState.Stopped);
        service.RuntimeInfo.StateHistory.Should().NotContain(transition => transition.CurrentState == HostedServiceState.Faulted);
        logs.Should().NotContain(entry => entry.Level >= LogLevel.Error);
    }

    // Mirrors an HttpClient timeout: the operation's own token source fires while the host is not stopping.
    private static async Task WaitForOwnTimeoutAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(HANG_GUARD);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, TestContext.Current.CancellationToken);
        while (!condition()) await Task.Delay(1, linked.Token);
    }

    private static ServiceProvider CreateProvider()
    {
        return new ServiceCollection()
            .AddScoped<IExecutionPipeline, PassthroughPipeline>()
            .BuildServiceProvider();
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private static IObservableInstanceRegistry CreateObservableRegistry()
        => new ObservableInstanceRegistry(Options.Create(new ModuleObservableInstanceOption()));

    private static IOptions<ModuleHostedServiceOption> CreateOptions()
        => Options.Create(new ModuleHostedServiceOption { DefaultHeartbeatInterval = HEARTBEAT });

    private sealed class ProbeBackgroundService(
        Func<ProbeBackgroundService, CancellationToken, Task> loop,
        ConcurrentQueue<LogEntry> logs,
        Action onHeartbeat,
        IServiceScopeFactory serviceScopeFactory)
        : MoBackgroundService(CreateObservableRegistry(), CreateOptions(), serviceScopeFactory, new CapturingLogger(logs))
    {
        public override string ServiceName => nameof(ProbeBackgroundService);

        // Finite startup services report their own outcome before the loop returns.
        public void RecordStartupBatchCompleted() => RecordState("Startup batch completed", HostedServiceState.Running);

        protected override Task OnHeartbeatAsync(CancellationToken cancellationToken)
        {
            onHeartbeat();
            return Task.CompletedTask;
        }

        protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken) => loop(this, stoppingToken);
    }

    private sealed class StopHookCancelsLoopService(
        ConcurrentQueue<LogEntry> logs,
        Action onHeartbeat,
        IServiceScopeFactory serviceScopeFactory)
        : MoBackgroundService(CreateObservableRegistry(), CreateOptions(), serviceScopeFactory, new CapturingLogger(logs))
    {
        private readonly CancellationTokenSource _inner = new();

        public override string ServiceName => nameof(StopHookCancelsLoopService);

        protected override Task OnHeartbeatAsync(CancellationToken cancellationToken)
        {
            onHeartbeat();
            return Task.CompletedTask;
        }

        protected override Task OnStoppingAsync(CancellationToken cancellationToken)
        {
            _inner.Cancel();
            return Task.CompletedTask;
        }

        protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _inner.Token);
            await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
        }
    }

    private sealed class CapturingLogger(ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
    }

    private sealed class PassthroughPipeline : IExecutionPipeline
    {
        public Task<TResult> ExecuteAsync<TInput, TResult>(
            ExecutionDescriptor descriptor,
            TInput input,
            object? target,
            ExecutionDelegate<TResult> terminal,
            CancellationToken cancellationToken = default,
            ExecutionFeatureCollection? features = null)
            => terminal();

        public Task ExecuteAsync<TInput>(
            ExecutionDescriptor descriptor,
            TInput input,
            object? target,
            Func<Task> terminal,
            CancellationToken cancellationToken = default,
            ExecutionFeatureCollection? features = null)
            => terminal();
    }
}
