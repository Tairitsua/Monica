using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class TestApplicationInitializerTests
{
    [Fact]
    public async Task CreateAsync_ShouldAwaitInitializersInOneScopeAndDisposeItBeforeStartingServices()
    {
        var events = new List<string>();
        var token = TestContext.Current.CancellationToken;
        await using var host = await new Factory(events, token).CreateAsync(cancellationToken: token);

        Assert.Equal(["scope", "first", "second", "disposed", "started"], events);
    }

    private sealed class Factory(List<string> events, CancellationToken token)
        : MonicaTestApplicationFactory<TestApplicationInitializerTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => static _ => false;

        protected override void ConfigureMonica(IMonicaBuilder builder) { }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped(_ => new SetupScope(events));
            foreach (var name in new[] { "first", "second" })
                services.AddScoped<ITestApplicationInitializer>(provider =>
                    new Initializer(provider.GetRequiredService<SetupScope>(), name, token));
            services.AddHostedService(_ => new StartupProbe(events));
        }
    }

    private sealed class SetupScope : IAsyncDisposable
    {
        public List<string> Events { get; }

        public SetupScope(List<string> events)
        {
            Events = events;
            events.Add("scope");
        }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Events.Add("disposed");
        }
    }

    private sealed class Initializer(SetupScope scope, string name, CancellationToken expected) : ITestApplicationInitializer
    {
        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            Assert.Equal(expected, cancellationToken);
            Assert.Equal(name == "first" ? "scope" : "first", scope.Events.Last());
            await Task.Yield();
            scope.Events.Add(name);
        }
    }

    private sealed class StartupProbe(List<string> events) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            events.Add("started");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
