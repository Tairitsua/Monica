using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.HostedService;

public sealed class MoBackgroundServiceTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);

    [Fact]
    public void PassiveHealth_UsesHeartbeatAgeWithoutInferringProgressOrChangingLifecycle()
    {
        var runtime = new HostedServiceRuntimeInfo("worker", typeof(Worker))
        {
            HeartbeatInterval = TimeSpan.FromMinutes(1),
            StartedAt = DateTime.UtcNow.AddMinutes(-5)
        };
        runtime.Record(NullLogger.Instance, "started", HostedServiceState.Running);
        Assert.False(runtime.IsHealthy);
        Assert.Equal(RuntimeResourceHealth.Degraded, runtime.Capture().Health);
        runtime.LastHeartbeat = DateTime.UtcNow;
        var reading = runtime.Capture();
        Assert.True(runtime.IsHealthy);
        Assert.Equal(RuntimeResourceHealth.Healthy, reading.Health);
        Assert.Equal(runtime.LastHeartbeat, reading.LastHeartbeatAt);
        Assert.Equal(HostedServiceState.Running, runtime.CurrentState);
        Assert.Null(reading.LastProgressAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteBackgroundAsync_WhenUnownedWorkFails_ShouldRecordFaultAndStopHeartbeat(bool canceled)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: token);
        var worker = app.Services.GetRequiredService<Worker>();
        var heartbeat = await worker.Heartbeat.Task.WaitAsync(HANG_GUARD, token);

        if (canceled) worker.Work.SetCanceled(new CancellationToken(canceled: true));
        else worker.Work.SetException(new InvalidOperationException("Worker failed."));
        await worker.ExecuteTask!.WaitAsync(HANG_GUARD, token);

        Assert.True(heartbeat.IsCancellationRequested);
        Assert.Equal(HostedServiceState.Faulted, worker.RuntimeInfo.CurrentState);
        Assert.Equal("Background work failed", worker.RuntimeInfo.CurrentFailure);
        var monitor = app.Services.GetRequiredService<global::Monica.Core.ObservableInstance.Models.IExceptionMonitor>();
        var id = worker.RuntimeInfo.InstanceId;
        var item = Assert.Single(monitor.Read(id, id, true).Entries);
        Assert.Equal(LogLevel.Error, item.Level);
        Assert.Contains(canceled ? "CanceledException" : "InvalidOperationException", item.TypeName);
        monitor.Clear(id, id);
        Assert.True(worker.RuntimeInfo.IsFaulted);
        Assert.False(app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task ExecuteBackgroundAsync_WhenFiniteWorkCompletes_ShouldKeepItsRecordedState()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory().CreateAsync(cancellationToken: token);
        var worker = app.Services.GetRequiredService<Worker>();

        worker.Work.SetResult();
        await worker.ExecuteTask!.WaitAsync(HANG_GUARD, token);

        Assert.Equal(HostedServiceState.Running, worker.RuntimeInfo.CurrentState);
    }

    private sealed class Factory : MonicaTestApplicationFactory<IMoHostedService>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Services.AddSingleton<Worker>();
            builder.Services.AddHostedService(provider => provider.GetRequiredService<Worker>());
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddExceptionMonitor();
            builder.AddHostedService(options => options.DefaultHeartbeatInterval = TimeSpan.FromMilliseconds(1));
        }
    }

    private sealed class Worker(IOptions<ModuleHostedServiceOption> options,
        IServiceScopeFactory scopes, ILogger<Worker> logger) : MoBackgroundService(options, scopes, logger)
    {
        internal TaskCompletionSource Work { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CancellationToken> Heartbeat { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task OnHeartbeatAsync(CancellationToken cancellationToken)
        {
            Heartbeat.TrySetResult(cancellationToken);
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        {
            await Work.Task.WaitAsync(stoppingToken);
            RecordState("Startup work completed", HostedServiceState.Running);
        }
    }
}
