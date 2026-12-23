using System.Diagnostics.Metrics;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Authority.Identity.Models;
using Monica.Modules;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Metrics;
using Monica.SignalR.Services.Support;
using NSubstitute;
using Xunit;

namespace Test.Monica.SignalR;

public sealed class SignalRLocalClientsTests
{
    [Fact]
    public async Task Local_UsesLiveConnectionsForOneHubAndTargetsOnlyTheSelectedTab()
    {
        var registry = new SignalRConnectionRegistry();
        var context = Substitute.For<IHubContext<UpdatesHub, IClient>>();
        var clients = Substitute.For<IHubClients<IClient>>();
        context.Clients.Returns(clients);
        var selected = Substitute.For<IClient>();
        clients.Client("second").Returns(selected);
        await using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new SignalRSendMetrics(services.GetRequiredService<IMeterFactory>(),
            Options.Create(new ModuleSignalROption { EnableSendMetrics = true }));
        var local = new UpdatesOperator(context, registry, metrics).Local;
        var connections = local.Connections;

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthorityClaimTypes.UserId, "42"), new Claim(AuthorityClaimTypes.Username, "alex")], "test"));
        var caller = Substitute.For<HubCallerContext>();
        caller.ConnectionId.Returns("first");
        caller.User.Returns(principal);
        using var hub = new UpdatesHub(registry) { Context = caller };
        await hub.OnConnectedAsync();
        registry.AddConnection(typeof(UpdatesHub), "second", principal);
        registry.AddConnection(typeof(OtherHub), "other", principal);
        registry.GetConnectionInfo("first")!.SaveState(7);
        registry.GetConnectionInfo("second")!.SaveState(12);

        Assert.Equal("42", Assert.Single(local.GetUsers()).Id);
        Assert.Equal("42", local.GetUser("alex")!.Id);
        Assert.True(local.IsUserOnline("42"));
        Assert.Equal(["first", "second"], connections.Select(c => c.ConnectionId).Order());
        var tab = Assert.Single(connections, c => c.GetState<int>() == 12);
        await tab.Client.Update(tab.GetState<int>());

        await selected.Received(1).Update(12);
        clients.Received(1).Client("second");
        clients.DidNotReceive().Client("first");
        clients.DidNotReceiveWithAnyArgs().User(default!);
        Assert.Equal(1, metrics.GetSnapshot().TotalCompletedCount);

        await hub.OnDisconnectedAsync(null);
        Assert.Equal("second", Assert.Single(connections).ConnectionId);
        registry.RemoveConnection("second");
        Assert.Empty(connections);
        Assert.False(local.IsUserOnline("42"));
        Assert.Null(local.GetUser("alex"));
    }

    public interface IClient : ISignalRHubContract
    {
        Task Update(int version);
    }

    public sealed class UpdatesHub(ISignalRConnectionRegistry registry)
        : SignalRHub<IClient>(registry, NullLogger.Instance);

    private sealed class OtherHub(ISignalRConnectionRegistry registry)
        : SignalRHub<IClient>(registry, NullLogger.Instance);

    private sealed class UpdatesOperator(
        IHubContext<UpdatesHub, IClient> context, ISignalRConnectionRegistry registry, SignalRSendMetrics metrics)
        : CurrentUserSignalRHubOperator<IClient, UpdatesHub>(context, registry, metrics);
}
