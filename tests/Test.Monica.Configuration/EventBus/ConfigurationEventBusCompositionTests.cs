using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EventBus.Services;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Providers.NoOp;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Configuration.EventBus;

public sealed class ConfigurationEventBusCompositionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("reload")]
    public void UseEventBus_WhenBridgeIsSelected_ShouldKeepConfigurationRegistration(string? key)
    {
        var builder = Host.CreateApplicationBuilder();
        if (key is null)
            builder.Services.AddSingleton<IEventBus, NoOpEventBus>();
        else
            builder.Services.AddKeyedSingleton<IEventBus, NoOpEventBus>(key);

        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            var configuration = monica.AddConfiguration();
            static void Configure(ModuleConfigurationEventBusOption options) => options.TopicName = "test.reload";
            var selected = key is null
                ? configuration.UseEventBus(Configure)
                : configuration.UseEventBus(key, Configure);
            Assert.Same(configuration, selected);
        });

        using var host = builder.Build();
        var bridge = host.Services.GetRequiredService<ModuleConfigurationEventBusOption>();
        Assert.Equal(key, bridge.ServiceKey);
        Assert.Equal("test.reload", bridge.TopicName);
    }

    [Fact]
    public void AddMonica_WhenManual_ShouldRetainExplicitNotificationsWithoutStartingASubscription()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKeyedSingleton<IEventBus, NoOpEventBus>("configuration");
        builder.AddMonica(monica =>
        {
            monica.ConfigureApplication(options => options.AutonomousWork = false);
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<ModuleConfigurationEventBus, ModuleConfigurationEventBusOption>(options =>
                options.ServiceKey = "configuration");
        });

        builder.Services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType == typeof(ConfigurationEventBusSubscriptionHostedService));
        builder.Services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IConfigurationChangeNotifier));
    }

    [Fact]
    public void AddMonica_WhenDefaultDistributedEventBusIsMissing_ShouldRejectComposition()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<ModuleConfigurationEventBus, ModuleConfigurationEventBusOption>();
        });

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*ModuleConfigurationEventBus*unkeyed IEventBus*");
    }

    [Fact]
    public void AddMonica_WhenHostOwnsSelectedKeyedDistributedEventBus_ShouldCompose()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKeyedSingleton<IEventBus, NoOpEventBus>("configuration");

        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<ModuleConfigurationEventBus, ModuleConfigurationEventBusOption>(options =>
                options.ServiceKey = "configuration");
        });

        using var host = builder.Build();
        host.Services.GetRequiredKeyedService<IEventBus>("configuration")
            .Should().BeOfType<NoOpEventBus>();
    }
}
