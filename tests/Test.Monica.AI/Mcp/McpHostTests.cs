using NSubstitute;
using Monica.AI.Skills;
using Monica.Core.Skills;
using Monica.Core.Skills.Models;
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
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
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
    public async Task StartingAsync_WhenServingALocalServer_ShouldNotReadTheCapabilityStore()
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
            .GetEntriesAsync(new AgentCapabilityState(), ct)).Should().ContainSingle().Which;
        entry.HostExposureActive.Should().BeFalse();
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

    private sealed class Runbook : Skill<Runbook>
    {
        public override SkillDefinition Definition { get; } = new("runbook", "Dispatch guide", "Review shipments first.");
    }

    [Fact]
    public async Task Publication_ShouldIncludeAnInstructionOnlySkillOnceAndExcludeToolsByAlias()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, skills: true,
            configureHost: builder => builder.Services.AddSingleton<Skill, Runbook>(),
            configureMcp: mcp => mcp.Publish("dispatch", tools =>
            {
                tools.Exclude("test_providers_count_providers");
                tools.IncludeSkills();
                tools.IncludeSkill<Runbook>();
            }),
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        await using var transport = McpTestApplicationFactory.CreateTransport(http, "dispatch");
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
        client.ServerInstructions.Should().Contain("Review shipments first.", Exactly.Once());
        client.ServerInstructions.Should().NotContain("test_providers_count_providers");
        (await client.ListToolsAsync(cancellationToken: ct)).Should().ContainSingle()
            .Which.Name.Should().Be("test_endpoints_get_route");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_ShouldCombineAvailableSkillsWithoutImplicitServers(bool aiEndpoints)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, skills: true, aiEndpoints: aiEndpoints,
            configureMcp: mcp => mcp.Publish("project", tools => tools.IncludeSkills()),
            authorize: auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var facade = scope.Resolve<McpFacade>();
        var endpoint = (await facade.GetManagementInfoAsync(ct)).Data!.McpEntries.OfType<McpCapabilityEntry>()
            .Should().ContainSingle().Which;
        endpoint.Name.Should().Be("project");
        endpoint.Origin.Should().Be(McpCatalogSourceKind.Publication);
        endpoint.HostExposureActive.Should().BeTrue();
        var manifest = (await facade.GetToolManifestAsync("project", ct)).Data!;
        manifest.Entries.Single(row => row.Owner == EndpointRouteSkill.NAME).Disposition.Should()
            .Be(aiEndpoints ? ToolDisposition.Published : ToolDisposition.MissingModule);

        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        await AssertNotExposedAsync(http, ProviderCountSkill.NAME, ct);
        await AssertNotExposedAsync(http, EndpointRouteSkill.NAME, ct);
        await using var transport = McpTestApplicationFactory.CreateTransport(http, "project");
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
        client.ServerInstructions.Should().Contain("Count the configured providers.");
        var resources = await client.ListResourcesAsync(cancellationToken: ct);
        var uri = resources.Should().ContainSingle().Which.Uri;
        var resource = await client.ReadResourceAsync(uri, cancellationToken: ct);
        resource.Contents.Should().ContainSingle().Which.Should()
            .BeOfType<ModelContextProtocol.Protocol.TextResourceContents>().Which.Text.Should().Contain("Provider guide");
        var tools = await client.ListToolsAsync(cancellationToken: ct);
        tools.Select(tool => tool.Name).Should().BeEquivalentTo(
            manifest.Entries.Where(e => e.Disposition == ToolDisposition.Published).Select(e => e.Name));
        endpoint.Tools.Select(tool => tool.Name).Should().BeEquivalentTo(tools.Select(tool => tool.Name));
        if (aiEndpoints)
        {
            var route = manifest.Entries.Single(row => row.Owner == EndpointRouteSkill.NAME);
            var tool = endpoint.Tools.Single(item => item.Name == route.Name);
            var parameter = tool.Parameters.Should().ContainSingle().Which;
            parameter.Name.Should().Be("path");
            parameter.IsRequired.Should().BeTrue();
            using var schema = System.Text.Json.JsonDocument.Parse(tool.ParametersSchemaJson!);
            schema.RootElement.GetProperty("properties").GetProperty(parameter.Name)
                .GetProperty("type").GetString().Should().Be(parameter.Type);
        }

        tools.Should().Contain(tool => tool.Name == "test_providers_count_providers");
        var count = await client.CallToolAsync("test_providers_count_providers", cancellationToken: ct);
        count.IsError.Should().NotBeTrue();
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
