using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Services;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

public sealed class McpHostExposureLifecycleTests
{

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
    public async Task StartingAsync_ShouldFreezeHostSelectionBeforeConcurrentHostedServicesStart()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var host = BuildUnstartedHost(files);
        var exposure = host.Services.GetRequiredService<McpHostExposureState>();
        var observer = host.Services.GetRequiredService<StartupObserver>();
        exposure.HttpEndpointsMapped.Should().BeTrue();
        exposure.TryGetSnapshot().Should().BeNull();

        await host.StartAsync(ct);
        observer.Started.Should().BeTrue();
        observer.Snapshot.Should().BeSameAs(exposure.GetRequiredSnapshot());
        observer.Snapshot!.IsServerExposed("PROJECT").Should().BeTrue();
        observer.Snapshot.IsServerExposed(ProviderCountSkill.NAME).Should().BeFalse();
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task StartingAsync_WhenManualMode_ShouldStillPublishExposure()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, skills: true,
            configureMcp: mcp => mcp.Publish("project", tools => tools.IncludeSkills()),
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous(),
            configureHost: builder =>
            {
                builder.Configuration["Application:AutonomousWork"] = "false";
            });

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        application.Application.Application.AutonomousWork.Should().BeFalse();
        application.Services.GetServices<IHostedService>().Should().ContainSingle(service => service is McpHostExposureLifecycle);
        application.Services.GetRequiredService<McpHostExposureState>().GetRequiredSnapshot().IsServerExposed("project")
            .Should().BeTrue();
        File.Exists(files.Files.GetPath("capabilities.json.lock")).Should().BeFalse();
    }

    // These scenarios intentionally own the unstarted host to observe the lifecycle barrier itself.
    private static WebApplication BuildUnstartedHost(FileChatStorageFixture files)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        builder.Services.AddSingleton<StartupObserver>();
        builder.Services.AddHostedService(services => services.GetRequiredService<StartupObserver>());
        builder.AddMonicaWithTestDiscovery(typeof(ProviderCountSkill).Assembly, McpTestApplicationFactory.IsTestSkill, monica =>
        {
            monica.ConfigureTypeDiscovery(options =>
            {
                options.ExcludeDefault();
                options.Add(typeof(ModuleMcp).Assembly, typeof(ProviderCountSkill).Assembly);
            });
            McpTestApplicationFactory.ConfigureModules(monica, files, skills: true,
                configureMcp: mcp => mcp.Publish("project", tools => tools.IncludeSkills()));
            monica.AddAuthorization(auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
        });
        var host = builder.Build();
        host.UseMonica();
        host.MapMonica();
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
}
