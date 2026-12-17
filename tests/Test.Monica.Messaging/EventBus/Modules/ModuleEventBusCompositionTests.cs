using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.EventBus.Modules;

public sealed class ModuleEventBusCompositionTests
{
    [Fact]
    public void Composition_WhenNoOpDistributedProviderIsSelected_ShouldValidateProviderFeature()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddEventBus(options => options.DisableAutoDiscovery = true)
                .UseNoOpDistributedEventBus();
        });

        compose.Should().NotThrow();
    }

    [Fact]
    public async Task Discovery_WhenSubscriptionsAreDisabled_ShouldRegisterTransientHandlers()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new HandlerRegistrationFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);

        Assert.Empty(app.Services.GetRequiredService<IEventSubscriptionRegistry>().GetAll());
        AssertTransient<LocalAndDistributedHandler>(scope);
        AssertTransient<OtherLocalHandler>(scope);
        AssertTransient<BatchHandler>(scope);
        AssertTransient<BaseOnlyHandler>(scope);
        AssertTransient<IDistributedEventHandler<DistributedNotice>>(scope);
        AssertTransient<IEventHandler<DistributedNotice>>(scope);
        AssertTransient<IDistributedBatchEventHandler<BatchNotice>>(scope);

        var handlers = scope.ServiceProvider.GetServices<ILocalEventHandler<LocalNotice>>().ToArray();
        handlers.Select(handler => handler.GetType()).Should()
            .BeEquivalentTo(new[] { typeof(LocalAndDistributedHandler), typeof(OtherLocalHandler) });
        Assert.All(scope.ServiceProvider.GetServices<ILocalEventHandler<LocalNotice>>(),
            handler => Assert.DoesNotContain(handlers, first => ReferenceEquals(first, handler)));
    }

    [Fact]
    public async Task Discovery_WhenConcreteHandlerIsExplicitlyRegistered_ShouldPreserveItsLifetime()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scopedApp = await new HandlerRegistrationFactory(registerScopedHandler: true)
            .CreateAsync(cancellationToken: token);
        await using var defaultApp = await new HandlerRegistrationFactory().CreateAsync(cancellationToken: token);
        await using var scope = scopedApp.CreateScope(token);
        await using var nextScope = scopedApp.CreateScope(token);
        await using var defaultScope = defaultApp.CreateScope(token);

        var handler = Assert.Single(scope.ServiceProvider.GetServices<LocalAndDistributedHandler>());
        Assert.Same(handler, scope.Resolve<LocalAndDistributedHandler>());
        Assert.NotSame(handler, nextScope.Resolve<LocalAndDistributedHandler>());
        AssertTransient<LocalAndDistributedHandler>(defaultScope);
    }

    private static void AssertTransient<TService>(MonicaTestScope scope) where TService : class
        => Assert.NotSame(scope.Resolve<TService>(), scope.Resolve<TService>());

    private sealed class HandlerRegistrationFactory(bool registerScopedHandler = false)
        : MonicaTestApplicationFactory<ModuleEventBusCompositionTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            static type => type == typeof(LocalAndDistributedHandler) || type == typeof(OtherLocalHandler) ||
                type == typeof(BatchHandler) || type == typeof(BaseOnlyHandler);

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            if (registerScopedHandler) builder.Services.AddScoped<LocalAndDistributedHandler>();
        }

        protected override void ConfigureMonica(IMonicaBuilder builder) =>
            builder.AddEventBus(options => options.DisableAutoDiscovery = true);
    }

    private sealed record LocalNotice;
    private sealed record DistributedNotice;
    private sealed record BatchNotice;

    private sealed class LocalAndDistributedHandler : ILocalEventHandler<LocalNotice>, IDistributedEventHandler<DistributedNotice>
    {
        public Task HandleEventAsync(LocalNotice eventData, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task HandleEventAsync(DistributedNotice eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class OtherLocalHandler : ILocalEventHandler<LocalNotice>
    {
        public Task HandleEventAsync(LocalNotice eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class BatchHandler : DistributedBatchEventHandler<BatchNotice>
    {
        public override Task HandleBatchAsync(IReadOnlyList<BatchNotice> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class BaseOnlyHandler : EventHandlerBase;
}
