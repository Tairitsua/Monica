using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Builder;
using Monica.Core;
using Monica.Core.TypeDiscovery.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.DataChannel.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Modules;

public sealed class ModuleDataChannelTests
{
    [Fact]
    public async Task ManualHost_DoesNotConstructSetupsAndKeepsHttpAvailable()
    {
        await using var app = await new ManualChannelFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(app.Services.GetRequiredService<IDataChannelManager>().FetchAll());
        Assert.Contains(app.Services.GetRequiredService<MonicaApplication>().ActivationResources,
            resource => resource.ImplementationType == typeof(ForbiddenSetup) && resource.Mode == ActivationMode.Manual);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.GetAsync("/channels", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed class ManualChannelFactory : MonicaTestApplicationFactory<ModuleDataChannelTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            base.ConfigureHost(builder);
            builder.Configuration["Application:AutonomousWork"] = "false";
        }
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.AddDataChannel().UseSetup<ForbiddenSetup>().UseManagementApi();
        }
    }

    private sealed class ForbiddenSetup : IDataChannelSetup
    {
        public ForbiddenSetup() => throw new InvalidOperationException("A held channel setup must not be constructed.");
        public void Setup(IDataChannelRegistrar channels) => throw new InvalidOperationException("A held channel setup must not execute.");
    }

    [Fact]
    public async Task AddDataChannel_WhenUsingNativePipeline_ShouldRunWithoutDaprDependencies()
    {
        await using var application = await new DataChannelTestApplicationFactory(new DataChannelScenario())
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(application.ModuleSnapshots,
            module => module.ModuleType.Assembly.GetName().Name is "Monica.Dapr" or "Monica.DataChannel.Dapr"
                or "Tairitsua.Monica.Dapr" or "Tairitsua.Monica.Dapr.DataChannel");
        var channel = application.Services.GetRequiredService<IDataChannelManager>().FetchAll().Single();
        await application.Services.GetRequiredService<IDataChannelManager>().GetWriter<string>(channel.Id).WriteAsync("native", TestContext.Current.CancellationToken);
        Assert.True(channel.Pipe.IsInitialized);
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.GetAsync("/channels", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using var dependencyManifest = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, $"{typeof(ModuleDataChannelTests).Assembly.GetName().Name}.deps.json"),
            TestContext.Current.CancellationToken));
        Assert.DoesNotContain(dependencyManifest.RootElement.GetProperty("libraries").EnumerateObject(),
            dependency => dependency.Name.StartsWith("Dapr.", StringComparison.OrdinalIgnoreCase)
                          || dependency.Name.StartsWith("Monica.Dapr/", StringComparison.OrdinalIgnoreCase)
                          || dependency.Name.StartsWith("Monica.DataChannel.Dapr/", StringComparison.OrdinalIgnoreCase)
                          || dependency.Name.StartsWith("Tairitsua.Monica.Dapr", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UseSetup_WhenSeveralContributorsAreRegistered_ShouldRunEachTypeOnceInOrderBeforeMaterialization()
    {
        var scenario = new SetupCompositionScenario();
        await using var application = await new SetupCompositionApplicationFactory(scenario)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        scenario.SetupCalls.Should().Equal("first", "second");
        scenario.MaterializedChannelCountsAtSetup.Should().Equal(0, 0);
        var channels = application.Services.GetRequiredService<IDataChannelManager>().FetchAll();
        channels.Select(channel => channel.Id).Should().BeEquivalentTo(new[] { "first", "second" });
        channels.Should().OnlyContain(channel => channel.Pipe.IsInitialized);
    }

    [Fact]
    public async Task UseSetup_WhenContributorsRepeatAChannelId_ShouldRejectBeforeMaterialization()
    {
        var scenario = new SetupCompositionScenario { DuplicateChannelId = true };
        var create = () => new SetupCompositionApplicationFactory(scenario)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        await create.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Data channel 'first' is already registered in the current host.");
        scenario.SetupCalls.Should().Equal("first", "second");
        scenario.MaterializedChannelCountsAtSetup.Should().Equal(0, 0);
    }

    [Fact]
    public async Task AddDataChannel_WhenSetupAndManagementApiAreSelected_ShouldExecuteProductionResultProjection()
    {
        var scenario = new DataChannelScenario();
        await using var application = await new DataChannelTestApplicationFactory(scenario, managementApi: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        application.Services.GetRequiredService<IResultErrorMessageProvider>().Should().NotBeNull();
        using var client = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.GetAsync("/channels", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var summary = await client.GetAsync("/channels/exceptions/summary", TestContext.Current.CancellationToken);
        summary.StatusCode.Should().Be(HttpStatusCode.OK);
        var channelPath = $"/channel/{Uri.EscapeDataString(scenario.Primary.Id)}";
        using var errors = await client.GetAsync($"{channelPath}/exceptions?count=1", TestContext.Current.CancellationToken);
        var errorBody = await errors.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        errors.StatusCode.Should().Be(HttpStatusCode.OK, "response body: {0}", errorBody);
        using var details = JsonDocument.Parse(errorBody);
        details.RootElement.GetProperty("data").GetProperty("channelId").GetString().Should().Be(scenario.Primary.Id);
        using var reset = await client.PostAsync($"{channelPath}/reinitialize", null, TestContext.Current.CancellationToken);
        reset.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var cleared = await client.DeleteAsync($"{channelPath}/exceptions", TestContext.Current.CancellationToken);
        cleared.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var options = application.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var envelope = JsonSerializer.Deserialize<Result<JsonElement>>(body, options)!;
        envelope.Status.Should().Be(ResultStatus.Ok);
        envelope.Message.Should().BeNullOrEmpty();
        envelope.Data.ValueKind.Should().Be(JsonValueKind.Array);
        envelope.Data.GetArrayLength().Should().Be(1);
        var channel = envelope.Data[0];
        channel.GetProperty("id").GetString().Should().Be(scenario.Primary.Id);
        channel.GetProperty("groupId").GetString().Should().Be(scenario.Primary.GroupId);
        channel.GetProperty("isInitialized").GetBoolean().Should().BeTrue();
        channel.GetProperty("registrationId").GetString().Should().NotBeNullOrEmpty();
        Assert.True(channel.TryGetProperty("localEndpoint", out _));
        Assert.True(channel.GetProperty("localContract").GetProperty("isApplication").GetBoolean());
        Assert.False(channel.GetProperty("peerContract").GetProperty("isApplication").GetBoolean());
        Assert.Equal(channel.GetProperty("localContract").GetProperty("sourceType").GetString(),
            channel.GetProperty("peerContract").GetProperty("destinationType").GetString());
        var metadata = channel.GetProperty("peerEndpoint").GetProperty("metadata");
        Assert.True(!metadata.TryGetProperty("json", out var json) || json.ValueKind == JsonValueKind.Null);
    }

    private sealed class SetupCompositionScenario
    {
        public bool DuplicateChannelId { get; init; }
        public List<string> SetupCalls { get; } = [];
        public List<int> MaterializedChannelCountsAtSetup { get; } = [];
    }

    private sealed class FirstChannelSetup(SetupCompositionScenario scenario, IDataChannelManager manager)
        : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar channels)
        {
            scenario.SetupCalls.Add("first");
            scenario.MaterializedChannelCountsAtSetup.Add(manager.FetchAll().Count);
            channels.Add(TestChannels.Loopback("first"));
        }
    }

    private sealed class SecondChannelSetup(SetupCompositionScenario scenario, IDataChannelManager manager)
        : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar channels)
        {
            scenario.SetupCalls.Add("second");
            scenario.MaterializedChannelCountsAtSetup.Add(manager.FetchAll().Count);
            channels.Add(TestChannels.Loopback(scenario.DuplicateChannelId ? "first" : "second"));
        }
    }

    private sealed class SetupCompositionApplicationFactory(SetupCompositionScenario scenario)
        : MonicaTestApplicationFactory<ModuleDataChannelTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.AddDataChannel()
                .UseSetup<FirstChannelSetup>()
                .UseSetup<SecondChannelSetup>()
                .UseSetup<FirstChannelSetup>();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton(scenario);
        }
    }
}
