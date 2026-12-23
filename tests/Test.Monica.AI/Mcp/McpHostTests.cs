using NSubstitute;
using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

public sealed class McpHostTests
{
    [Fact]
    public async Task Composition_WhenClientOnly_ShouldNotRegisterServerInfrastructure()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files);

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        var services = application.Services;
        services.GetRequiredService<McpHostExposureState>().GetRequiredSnapshot()
            .Should().BeSameAs(McpHostExposureSnapshot.Empty);
        services.GetServices<IConfigureOptions<McpServerOptions>>().Should().BeEmpty();
        services.GetServices<IConfigureOptions<HttpServerTransportOptions>>().Should().BeEmpty();
        services.GetServices<MatcherPolicy>().Should().NotContain(policy => policy is MonicaMcpEndpointSelectorPolicy);
        services.GetServices<IHostedService>().Should()
            .NotContain(service => service is McpHostExposureLifecycle || service is MonicaStdioMcpHostedService);
        services.GetServices<IHostedService>().Should()
            .NotContain(service => service.GetType().Assembly == typeof(HttpServerTransportOptions).Assembly);
        services.GetRequiredService<McpConnectivityService>().Should().NotBeNull();
        (await services.GetRequiredService<MonicaMcpCatalog>().GetEntriesAsync(new AgentCapabilityState(), ct))
            .Should().BeEmpty();
        await using var scope = application.CreateScope(ct);
        scope.Resolve<McpFacade>().Should().NotBeNull();
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using var response = await McpTestApplicationFactory.InitializeAsync(http, "does-not-exist", ct);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StartingAsync_WhenNoSkillMcpCandidates_ShouldNotReadTheCapabilityStore()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var source = Substitute.For<IAgentCapabilityStateSource>();
        var factory = new McpTestApplicationFactory(files, [new TestMcpServer("independent")],
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());

        await using var application = await factory.CreateAsync(seams => seams.With(source), ct);

        application.Services.GetRequiredService<McpHostExposureState>().GetRequiredSnapshot()
            .IsServerExposed("independent").Should().BeTrue();
        await source.DidNotReceive().LoadAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartingAsync_WhenNonWebHostHasHttpCandidate_ShouldNotExposeIt()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options =>
            {
                options.ExcludeDefault();
                options.Add(typeof(ModuleMcp).Assembly);
            });
            McpTestApplicationFactory.ConfigureModules(monica, files, [new TestMcpServer("http-only")]);
        });
        using var host = builder.Build();

        await host.StartAsync(ct);

        var exposure = host.Services.GetRequiredService<McpHostExposureState>();
        exposure.HttpEndpointsMapped.Should().BeFalse();
        exposure.GetRequiredSnapshot().HasExposedHttpServers.Should().BeFalse();
        var entry = (await host.Services.GetRequiredService<MonicaMcpCatalog>()
            .GetCapabilityEntriesAsync(new AgentCapabilityState(), ct)).Should().ContainSingle().Which;
        entry.McpHostExposureActive.Should().BeFalse();
        host.Services.GetServices<IConfigureOptions<HttpServerTransportOptions>>().Should().BeEmpty();
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task StartingAsync_WhenStdioOnly_ShouldPublishAggregateWithoutHttpAuthorization()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files,
            [new TestMcpServer("stdio-only", McpServerTransportKind.Stdio)],
            configureServices: services =>
            {
                // Keep the real exposure lifecycle but do not let the SDK take over the test runner's console.
                services.Remove(services.Single(descriptor => !descriptor.IsKeyedService
                    && descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(MonicaStdioMcpHostedService)));
            });

        await using var application = await factory.CreateAsync(cancellationToken: ct);

        var exposure = application.Services.GetRequiredService<McpHostExposureState>();
        exposure.HttpEndpointsMapped.Should().BeFalse();
        var snapshot = exposure.GetRequiredSnapshot();
        snapshot.HasExposedStdioServers.Should().BeTrue();
        snapshot.HasExposedHttpServers.Should().BeFalse();
        snapshot.StdioServers.Should().ContainSingle();
        snapshot.StdioImplementation!.Name.Should().Be("stdio-only");
        snapshot.StdioInstructions.Should().Be("Instructions for stdio-only.");
        snapshot.StdioTools.Select(tool => tool.ProtocolTool.Name).Should().BeEquivalentTo(
            ["ping", "private-error", "explicit-error", "protocol-error"]);
        snapshot.IsServerExposed("STDIO-ONLY").Should().BeTrue();

        var optionsFactory = application.Services.GetRequiredService<IOptionsFactory<McpServerOptions>>();
        var first = optionsFactory.Create(Options.DefaultName);
        var second = optionsFactory.Create(Options.DefaultName);
        McpTransportOptions.Apply(first, snapshot.StdioImplementation, snapshot.StdioInstructions, snapshot.StdioTools);
        McpTransportOptions.Apply(second, snapshot.StdioImplementation, snapshot.StdioInstructions, snapshot.StdioTools);
        first.ServerInfo!.Name = "changed";
        first.ToolCollection!.Clear();
        second.ServerInfo!.Name.Should().Be("stdio-only");
        second.ToolCollection!.Count.Should().Be(snapshot.StdioTools.Length);
        snapshot.StdioImplementation.Name.Should().Be("stdio-only");
    }

    [Fact]
    public async Task StartingAsync_WhenStdioToolsCollide_ShouldFailBeforeTransportStarts()
    {
        using var files = new FileChatStorageFixture();
        var factory = new McpTestApplicationFactory(files,
            [new TestMcpServer("stdio-one", McpServerTransportKind.Stdio),
                new TestMcpServer("stdio-two", McpServerTransportKind.Stdio)]);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));

        failure.Message.Should().Contain("Duplicate stdio MCP server tool names")
            .And.Contain("ping").And.Contain("stdio-one").And.Contain("stdio-two");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpSkillExposure_WhenToggled_ShouldChangeOnlyAtNextStart(bool aiEndpoints)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, skills: true, aiEndpoints: aiEndpoints,
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
        string[] expectedServers = aiEndpoints ? [ProviderCountSkill.NAME, EndpointRouteSkill.NAME] : [ProviderCountSkill.NAME];
        await using (var application = await factory.CreateAsync(cancellationToken: ct))
        {
            await using var commandScope = application.CreateScope(ct);
            var capabilityService = commandScope.Resolve<IAgentCapabilityService>();
            var info = await capabilityService.GetManagementInfoAsync(ct);
            info.Skills.Where(skill => skill.Name == ProviderCountSkill.NAME || skill.Name == EndpointRouteSkill.NAME)
                .Should().HaveCount(2).And.OnlyContain(skill => !skill.IsMcpServerExposureEnabled);
            info.McpEntries.Select(entry => entry.Name).Should().BeEquivalentTo(expectedServers);
            info.McpEntries.Should().OnlyContain(entry => entry.McpHostExposureActive == false);
            using var http = McpTestApplicationFactory.CreateHttpClient(application);
            await AssertNotExposedAsync(http, ProviderCountSkill.NAME, ct);
            await AssertNotExposedAsync(http, EndpointRouteSkill.NAME, ct);
            await AssertNotExposedAsync(http, "does-not-exist", ct);

            await using var scope = application.CreateScope(ct);
            var connectivity = await scope.Resolve<McpFacade>().TestConnectivityAsync(ProviderCountSkill.NAME, ct);
            connectivity.Status.Should().Be(ResultStatus.Ok);
            connectivity.Data.Should().NotBeNull();
            connectivity.Data!.Success.Should().BeFalse();
            connectivity.Data.Message.Should().Be(McpCapabilityMessageCode.Connectivity.LocalServerNotExposedAtStartup);
            connectivity.Data.ToolCount.Should().Be(0);

            foreach (var name in expectedServers)
            {
                await capabilityService.SetSkillMcpServerEnabledAsync(name, true, ct: ct);
                var updated = await capabilityService.GetManagementInfoAsync(ct);
                updated.Skills.Single(skill => skill.Name == name).IsMcpServerExposureEnabled.Should().BeTrue();
                updated.McpEntries.Single(entry => entry.Name == name).McpHostExposureActive.Should().BeFalse();
                await AssertNotExposedAsync(http, name, ct);
            }
        }

        await using (var restarted = await factory.CreateAsync(cancellationToken: ct))
        {
            await using var commandScope = restarted.CreateScope(ct);
            var info = await commandScope.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
            info.McpEntries.Should().OnlyContain(entry => entry.McpHostExposureActive == true);
            info.McpEntries.Select(entry => entry.Name).Should().BeEquivalentTo(expectedServers);
            using var http = McpTestApplicationFactory.CreateHttpClient(restarted);
            foreach (var name in expectedServers)
            {
                await using var transport = McpTestApplicationFactory.CreateTransport(http, name);
                await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
                client.ServerInfo.Name.Should().Be(name);
                client.ServerInstructions.Should().NotBeNullOrWhiteSpace();
                var tools = await client.ListToolsAsync(cancellationToken: ct);
                tools.Should().Contain(tool => tool.Name ==
                    (name == ProviderCountSkill.NAME ? ProviderCountSkill.TOOL : EndpointRouteSkill.TOOL));
            }

            await AssertNotExposedAsync(http, "does-not-exist", ct);
            if (!aiEndpoints)
                await AssertNotExposedAsync(http, EndpointRouteSkill.NAME, ct);
        }
    }

    [Fact]
    public async Task StartingAsync_WhenMultipleHttpServersUseStatefulTransport_ShouldReject()
    {
        using var files = new FileChatStorageFixture();
        var factory = new McpTestApplicationFactory(files,
            [new TestMcpServer("one"), new TestMcpServer("two")],
            configureMcp: mcp => mcp.ConfigureMcpHttpEndpoint(stateless: false),
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));

        failure.Message.Should().Contain("McpHttpStateless = true").And.Contain("MCP SDK 1.2.0");
    }

    private static async Task AssertNotExposedAsync(HttpClient http, string serverName, CancellationToken ct)
    {
        using var response = await McpTestApplicationFactory.InitializeAsync(http, serverName, ct);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(ct)).Should().NotContain("serverInfo").And.NotContain("instructions");
    }
}
