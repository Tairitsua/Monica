using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Mediator;
using Monica.Core.Modularity.Abstractions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Hosting.DiscoveryIsolation;

public sealed class DiscoveryIsolationTests
{
    [Fact]
    public async Task CreateAsync_WhenParallelHostsShareTestAssembly_ShouldDiscoverOnlyTheirOwnBusinessTypes()
    {
        Type[] firstTypes = [typeof(FirstRequest), typeof(FirstHandler), typeof(FirstArgs), typeof(FirstJob), typeof(FirstController)];
        Type[] secondTypes = [typeof(SecondRequest), typeof(SecondHandler), typeof(SecondArgs), typeof(SecondJob), typeof(SecondController)];
        var token = TestContext.Current.CancellationToken;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;

        async Task VerifyAsync<TRequest, TOtherRequest>(Type[] included, TRequest request, Type job, string route, string otherRoute, string expected)
            where TRequest : IRequest<string>
            where TOtherRequest : IRequest<string>
        {
            await using var host = await new Factory(included).CreateAsync(cancellationToken: token);
            Assert.False(host.Application.Modules.IsRegistered(typeof(ModuleRepository)));
            Assert.False(host.Application.Modules.IsRegistered(typeof(ModuleModelQuery)));
            if (Interlocked.Increment(ref arrivals) == 2) bothStarted.SetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), token);

            var finder = host.Application.TypeFinder;
            var snapshot = finder.GetTypes();
            Assert.Same(snapshot, finder.GetTypes());
            Assert.Equal(included.OrderBy(type => type.FullName),
                snapshot.Where(type => type.Assembly == typeof(DiscoveryIsolationTests).Assembly).OrderBy(type => type.FullName));
            Assert.Equal(typeof(MonicaApplication).Assembly.GetTypes().OrderBy(type => type.FullName),
                snapshot.Where(type => type.Assembly == typeof(MonicaApplication).Assembly).OrderBy(type => type.FullName));

            await using var scope = host.CreateScope(token);
            var controller = included.Single(type => typeof(ControllerBase).IsAssignableFrom(type));
            Assert.NotSame(scope.ServiceProvider.GetRequiredService(controller), scope.ServiceProvider.GetRequiredService(controller));
            Assert.Equal(expected, await scope.Resolve<IMediator>().Send(request, token));
            Assert.Null(scope.ServiceProvider.GetService<IRequestHandler<TOtherRequest, string>>());
            Assert.Equal(job, Assert.Single(host.Services.GetRequiredService<IReadOnlyList<LocalJobDefinition>>()).JobClrType);

            using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
            using var ownResponse = await client.GetAsync(route, token);
            using var otherResponse = await client.GetAsync(otherRoute, token);
            Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, otherResponse.StatusCode);
        }

        await Task.WhenAll(
            Task.Run(() => VerifyAsync<FirstRequest, SecondRequest>(firstTypes, new FirstRequest(),
                typeof(FirstJob), "/discovery-isolation/first", "/discovery-isolation/second", "first"), token),
            Task.Run(() => VerifyAsync<SecondRequest, FirstRequest>(secondTypes, new SecondRequest(),
                typeof(SecondJob), "/discovery-isolation/second", "/discovery-isolation/first", "second"), token));
    }

    private sealed class Factory(Type[] included) : MonicaTestApplicationFactory<DiscoveryIsolationTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(DiscoveryIsolationTests).Assembly, typeof(MonicaApplication).Assembly];

        protected override Func<Type, bool> FilterDiscoveredType => included.Contains;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.AutonomousWork = false);
            builder.AddMediator();
            builder.AddAutoControllers();
            builder.AddJobScheduler(options => options.ProjectName = "discovery-isolation")
                .UseSchedulerScope("discovery-isolation").UseInMemoryStore();
        }
    }
}

public sealed record FirstRequest : IRequest<string>;
public sealed record SecondRequest : IRequest<string>;

public sealed class FirstHandler : IRequestHandler<FirstRequest, string>
{
    public Task<string> Handle(FirstRequest request, CancellationToken cancellationToken) => Task.FromResult("first");
}

public sealed class SecondHandler : IRequestHandler<SecondRequest, string>
{
    public Task<string> Handle(SecondRequest request, CancellationToken cancellationToken) => Task.FromResult("second");
}

public sealed record FirstArgs;
public sealed record SecondArgs;

public sealed class FirstJob : ITriggeredJob<FirstArgs>
{
    public Task ExecuteAsync(FirstArgs args, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class SecondJob : ITriggeredJob<SecondArgs>
{
    public Task ExecuteAsync(SecondArgs args, CancellationToken cancellationToken) => Task.CompletedTask;
}

[ApiController, Route("discovery-isolation/first")]
public sealed class FirstController : ControllerBase
{
    [HttpGet]
    public string Get() => "first";
}

[ApiController, Route("discovery-isolation/second")]
public sealed class SecondController : ControllerBase
{
    [HttpGet]
    public string Get() => "second";
}
