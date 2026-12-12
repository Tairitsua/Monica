using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.HostedService;

public sealed class MoBackgroundServiceTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);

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
        var fault = worker.RuntimeInfo.StateHistory[^1];
        if (canceled) Assert.IsAssignableFrom<OperationCanceledException>(fault.Exception);
        else Assert.IsType<InvalidOperationException>(fault.Exception);
        var tracker = app.Services.GetRequiredService<IObservableInstanceRegistry>().GetById(worker.RuntimeInfo.InstanceId);
        Assert.Equal(LogLevel.Error, tracker!.CurrentLogLevel);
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

        protected override void ConfigureMonica(IMonicaBuilder builder) =>
            builder.AddHostedService(options => options.DefaultHeartbeatInterval = TimeSpan.FromMilliseconds(1));
    }

    private sealed class Worker(IObservableInstanceRegistry registry, IOptions<ModuleHostedServiceOption> options,
        IServiceScopeFactory scopes) : MoBackgroundService(registry, options, scopes, NullLogger.Instance)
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
