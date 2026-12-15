using Microsoft.AspNetCore.Routing;
using Monica.Core.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Authority.Identity.Abstractions;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Facades;
using Monica.SignalR.Models;
using Monica.SignalR.Metrics;
using Monica.Testing.Hosting;
using NSubstitute;
using Xunit;

namespace Test.Monica.SignalR.Facades;

public sealed class SignalRDebugCallbackTests
{
    [Fact]
    public async Task View_WhenGrantedAlone_ShouldProtectCallbacksAndLeaveConsumerHubsIndependent()
    {
        var factory = new ProbeFactory(false, inspectOnly: true);
        var token = TestContext.Current.CancellationToken;
        await using var app = await factory.CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var facade = scope.Resolve<SignalRFacade>();
        Assert.Equal(ResultStatus.Ok, (await facade.GetHubInfosAsync()).Status);
        var denied = await facade.SendDebugCallbackAsync("/probe", "browser-id", nameof(ProbeHub.Echo), [42], token);
        Assert.Equal(ResultStatus.Unauthorized, denied.Status);
        Assert.Equal(0, (await facade.GetSendDiagnosticsAsync()).Data!.TotalStartedCount);
        factory.HubClients.DidNotReceive().Client(Arg.Any<string>());

        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var hub = Assert.Single(routes, e => e.RoutePattern.RawText == "/probe");
        Assert.Null(hub.Metadata.GetMetadata<OperationalAccessContract>());
        foreach (var path in new[] { "/signalr/hubs", "/signalr/connected-users", "/signalr/send-diagnostics" })
        {
            var route = Assert.Single(routes, e => e.RoutePattern.RawText == path);
            Assert.NotNull(route.Metadata.GetMetadata<OperationalAccessContract>());
            Assert.Equal(SignalRPermissions.View, route.Metadata.GetMetadata<PermissionEndpointMetadata>()?.Permission);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendDebugCallbackAsync_WhenMapped_ShouldSendOnlyToSelectedConnectionAndRespectRedaction(bool includeIdentifiers)
    {
        var factory = new ProbeFactory(includeIdentifiers);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<SignalRFacade>();
        var result = await facade.SendDebugCallbackAsync("/probe", "browser-id", nameof(ProbeHub.Echo), [42], TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.Ok, result.Status);
        await factory.Client.Received(1).SendCoreAsync(nameof(ProbeHub.Echo), Arg.Is<object?[]>(values => values.Length == 1 && (int)values[0]! == 42), TestContext.Current.CancellationToken);
        factory.HubClients.Received(1).Client("browser-id");
        factory.HubClients.DidNotReceive().AllExcept(Arg.Any<IReadOnlyList<string>>());
        var snapshot = (await facade.GetSendDiagnosticsAsync()).Data!;
        Assert.Equal(includeIdentifiers, snapshot.IncludesTargetIdentifiers);
        Assert.Equal(1, snapshot.TotalCompletedCount);
        Assert.Equal(0, snapshot.TotalFailedCount);
        var target = Assert.Single(snapshot.Metrics);
        Assert.Equal(SignalRSendTargetKind.Client, target.TargetKind);
        Assert.Equal(1, target.TargetCount);
        Assert.Equal(includeIdentifiers ? ["browser-id"] : Array.Empty<string>(), target.TargetIdentifiers);
    }

    [Fact]
    public async Task SendDebugCallbackAsync_WhenMethodIsNotDeclared_ShouldFailWithoutSending()
    {
        var factory = new ProbeFactory(false);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<SignalRFacade>();
        var result = await facade.SendDebugCallbackAsync("/probe", "browser-id", "Missing", [], TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.InternalError, result.Status);
        Assert.NotEmpty(result.Message!);
        Assert.Empty((await facade.GetSendDiagnosticsAsync()).Data!.Metrics);
        factory.HubClients.DidNotReceive().Client(Arg.Any<string>());
    }

    [Fact]
    public async Task SendDebugCallbackAsync_WhenTransportFails_ShouldRetainFailedObservation()
    {
        var factory = new ProbeFactory(false);
        factory.Client.SendCoreAsync(Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Transport failed.")));
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<SignalRFacade>();
        var result = await facade.SendDebugCallbackAsync("/probe", "browser-id", nameof(ProbeHub.Echo), [42], TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.InternalError, result.Status);
        var snapshot = (await facade.GetSendDiagnosticsAsync()).Data!;
        Assert.Equal(1, snapshot.TotalStartedCount);
        Assert.Equal(1, snapshot.TotalFailedCount);
        Assert.Equal(0, snapshot.PendingSendCount);
        Assert.Equal(0, snapshot.TotalCompletedCount);
    }

    private sealed class ProbeFactory(bool includeIdentifiers, bool inspectOnly = false) : MonicaTestApplicationFactory<SignalRDebugCallbackTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.SignalR");

        public ISingleClientProxy Client { get; } = Substitute.For<ISingleClientProxy>();
        public IHubClients HubClients { get; } = Substitute.For<IHubClients>();
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth =>
            {
                auth.For(SignalRPermissions.View).AllowAnonymous();
                if (!inspectOnly) auth.For(SignalRPermissions.Send).AllowAnonymous();
            });
            builder.AddSignalR(options =>
            {
                options.EnableMinimalApi = true;
                options.EnableSendMetrics = true;
                options.IncludeSendDiagnosticTargetIdentifiers = includeIdentifiers;
            })
            .AddSignalR<ISignalRHubOperator<IProbeClient, ICurrentUser>, ProbeOperator, IProbeClient, ICurrentUser>()
            .MapSignalRHub<ProbeHub>("/probe");
        }
        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            var context = Substitute.For<IHubContext<ProbeHub>>();
            context.Clients.Returns(HubClients);
            HubClients.Client(Arg.Any<string>()).Returns(Client);
            services.AddSingleton(context);
        }
    }
    public interface IProbeClient : ISignalRHubContract { Task Echo(int value); }
    public sealed class ProbeHub(ISignalRConnectionRegistry registry, ILogger<ProbeHub> logger) : SignalRHub<IProbeClient>(registry, logger)
    { public Task Echo(int value) => Task.CompletedTask; }
    public sealed class ProbeOperator(IHubContext<ProbeHub, IProbeClient> context, ISignalRConnectionRegistry registry, SignalRSendMetrics metrics)
        : CurrentUserSignalRHubOperator<IProbeClient, ProbeHub>(context, registry, metrics);
}
