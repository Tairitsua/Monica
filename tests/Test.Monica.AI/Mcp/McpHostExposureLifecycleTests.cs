using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Services;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

public sealed class McpHostExposureLifecycleTests
{
    private const string LOOKUP = "knowledge-base-lookup";
    private static readonly TimeSpan STARTUP_TIMEOUT = TimeSpan.FromSeconds(15);

    [Fact]
    public void GetRequiredSnapshot_WhenNotPublished_ShouldFailUntilStartupCompletes()
    {
        var state = new McpHostExposureState();

        state.TryGetSnapshot().Should().BeNull();
        Action read = () => state.GetRequiredSnapshot();
        read.Should().Throw<InvalidOperationException>();

        state.Publish(McpHostExposureSnapshot.Empty);
        state.GetRequiredSnapshot().Should().BeSameAs(McpHostExposureSnapshot.Empty);
        Action publishAgain = () => state.Publish(McpHostExposureSnapshot.Empty);
        publishAgain.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task StartingAsync_WhenStoreIsPending_ShouldAwaitItBeforeConcurrentHostedServicesStart()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var store = new BlockingStateStore();
        await using var host = BuildUnstartedHost(files, store);
        var exposure = host.Services.GetRequiredService<McpHostExposureState>();
        var observer = host.Services.GetRequiredService<StartupObserver>();
        var desired = new AgentCapabilityState();
        desired.SetSkillMcpServerEnabled(LOOKUP, true);
        exposure.HttpEndpointsMapped.Should().BeTrue();
        exposure.TryGetSnapshot().Should().BeNull();

        // The outer task completes when StartAsync returns, not when the returned startup task completes.
        var invocation = Task.Factory.StartNew(() => host.StartAsync(cancellation.Token),
            CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        try
        {
            var startup = await invocation.WaitAsync(STARTUP_TIMEOUT, ct);
            await store.Entered.Task.WaitAsync(STARTUP_TIMEOUT, ct);
            startup.IsCompleted.Should().BeFalse();
            observer.Started.Should().BeFalse();
            exposure.TryGetSnapshot().Should().BeNull();

            store.Release.TrySetResult(desired);
            await startup.WaitAsync(STARTUP_TIMEOUT, ct);
            observer.Started.Should().BeTrue();
            observer.Snapshot.Should().BeSameAs(exposure.GetRequiredSnapshot());
            exposure.GetRequiredSnapshot().IsServerExposed(LOOKUP.ToUpperInvariant()).Should().BeTrue();

            desired.SetSkillMcpServerEnabled(LOOKUP, false);
            exposure.GetRequiredSnapshot().IsServerExposed(LOOKUP).Should().BeTrue();
            store.LoadCalls.Should().Be(1);
            await host.StopAsync(ct);
        }
        finally
        {
            cancellation.Cancel();
            store.Release.TrySetResult(desired);
        }
    }

    [Fact]
    public async Task StartingAsync_WhenCancelled_ShouldCancelTheStoreAndNotPublishExposure()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        using var startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var store = new BlockingStateStore();
        await using var host = BuildUnstartedHost(files, store);

        var invocation = Task.Factory.StartNew(() => host.StartAsync(startupCancellation.Token),
            CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        try
        {
            var startup = await invocation.WaitAsync(STARTUP_TIMEOUT, ct);
            var storeToken = await store.Entered.Task.WaitAsync(STARTUP_TIMEOUT, ct);
            storeToken.CanBeCanceled.Should().BeTrue();

            startupCancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup.WaitAsync(STARTUP_TIMEOUT, ct));
            storeToken.IsCancellationRequested.Should().BeTrue();
            host.Services.GetRequiredService<McpHostExposureState>().TryGetSnapshot().Should().BeNull();
            host.Services.GetRequiredService<StartupObserver>().Started.Should().BeFalse();
        }
        finally
        {
            startupCancellation.Cancel();
            store.Release.TrySetResult(new AgentCapabilityState());
        }
    }

    [Fact]
    public async Task StartingAsync_WhenManualMode_ShouldStillPublishExposure()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var desired = new AgentCapabilityState();
        desired.SetSkillMcpServerEnabled(LOOKUP, true);
        await files.Files.WriteAsync("capabilities.json", desired, ct);
        var factory = new McpTestApplicationFactory(files, knowledgeBase: true,
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous(),
            configureHost: builder => builder.Configuration["Application:AutonomousWork"] = "false");

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        application.Application.Application.AutonomousWork.Should().BeFalse();
        application.Services.GetServices<IHostedService>().Should().ContainSingle(service => service is McpHostExposureLifecycle);
        application.Services.GetRequiredService<McpHostExposureState>().GetRequiredSnapshot().IsServerExposed(LOOKUP)
            .Should().BeTrue();
        File.Exists(files.Files.GetPath("capabilities.json.lock")).Should().BeFalse();
    }

    [Fact]
    public async Task StartingAsync_WhenSkillCapabilityStateIsCorrupt_ShouldFailStartup()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var path = files.Files.GetPath("capabilities.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{broken", ct);
        var factory = new McpTestApplicationFactory(files, knowledgeBase: true,
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());

        await Assert.ThrowsAsync<JsonException>(() => factory.CreateAsync(cancellationToken: ct));

        (await File.ReadAllTextAsync(path, ct)).Should().Be("{broken");
        File.Exists(path + ".lock").Should().BeFalse();
    }

    // These scenarios intentionally own the unstarted host to observe the lifecycle barrier itself.
    private static WebApplication BuildUnstartedHost(FileChatStorageFixture files, BlockingStateStore store)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        builder.Services.AddSingleton<IAgentCapabilityStateStore>(store);
        builder.Services.AddSingleton<StartupObserver>();
        builder.Services.AddHostedService(services => services.GetRequiredService<StartupObserver>());
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options =>
            {
                options.ExcludeDefault();
                options.Add(typeof(ModuleMcp).Assembly);
            });
            McpTestApplicationFactory.ConfigureModules(monica, files, knowledgeBase: true);
            monica.AddAuthorization(auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
        });
        var host = builder.Build();
        host.UseMonica();
        host.MapMonica();
        store.LoadCalls.Should().Be(0);
        store.AllowLoading = true;
        return host;
    }

    private sealed class StartupObserver(McpHostExposureState exposure) : IHostedService
    {
        public bool Started { get; private set; }
        public McpHostExposureSnapshot? Snapshot { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Snapshot = exposure.GetRequiredSnapshot();
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class BlockingStateStore : IAgentCapabilityStateStore
    {
        private int _loadCalls;
        public int LoadCalls => Volatile.Read(ref _loadCalls);
        public bool AllowLoading { get; set; }
        public TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AgentCapabilityState> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AgentCapabilityState> LoadAsync(CancellationToken ct = default)
        {
            if (!AllowLoading)
                throw new InvalidOperationException("The capability store must not be loaded before the host starts.");

            Interlocked.Increment(ref _loadCalls);
            Entered.TrySetResult(ct);
            return Release.Task.WaitAsync(ct);
        }

        public Task<AgentCapabilityState> UpdateAsync(Func<AgentCapabilityState, bool> update, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
