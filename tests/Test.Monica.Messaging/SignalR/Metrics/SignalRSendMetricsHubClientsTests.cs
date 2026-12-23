using System.Diagnostics.Metrics;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Monica.Authority.Identity.Models;
using Monica.Modules;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Metrics;
using Monica.SignalR.Models;
using Monica.SignalR.Services.Support;
using AwesomeAssertions;
using Xunit;

namespace Test.Monica.SignalR.Metrics;

internal interface ITestHubContract
{
    Task ReceiveTestMessage(string user, string message);
}

public sealed class SignalRSendMetricsHubClientsTests
{
    [Fact]
    public async Task User_WhenTargetUserIsOnline_ShouldCaptureUsernameAsDisplayName()
    {
        var userId = Guid.NewGuid().ToString();
        var registry = new RecordingRegistry(Connection(userId, "alice"));
        var (clients, metrics) = CreateClients(registry, includeTargetIdentifiers: true);

        await clients.User(userId).ReceiveTestMessage("a", "b");

        var row = GetSingleMetricRow(metrics);
        row.TargetIdentifiers.Should().ContainSingle().Which.Should().Be(userId);
        row.TargetIdentifierDisplayNames.Should().ContainSingle().Which.Should().Be("alice");
        registry.Reads.Should().Be(1);
    }

    [Fact]
    public async Task User_WhenTargetUserIsOffline_ShouldFallBackToEmptyDisplayName()
    {
        var (clients, metrics) = CreateClients(new SignalRConnectionRegistry(), includeTargetIdentifiers: true);
        var offlineUserId = Guid.NewGuid().ToString();

        await clients.User(offlineUserId).ReceiveTestMessage("a", "b");

        var row = GetSingleMetricRow(metrics);
        row.TargetIdentifierDisplayNames.Should().ContainSingle().Which.Should().BeEmpty();
    }

    [Fact]
    public async Task Users_WhenTargetsMixOnlineAndOfflineUsers_ShouldAlignDisplayNamesWithIdentifiers()
    {
        var onlineUserId = Guid.NewGuid().ToString();
        var registry = new RecordingRegistry(
            Connection(onlineUserId, " "),
            Connection(onlineUserId, "bob"),
            Connection(onlineUserId, "later"));
        var (clients, metrics) = CreateClients(registry, includeTargetIdentifiers: true);
        var offlineUserId = Guid.NewGuid().ToString();

        await clients.Users([onlineUserId, offlineUserId, onlineUserId]).ReceiveTestMessage("a", "b");

        var row = GetSingleMetricRow(metrics);
        row.TargetIdentifiers.Should().Equal([onlineUserId, offlineUserId, onlineUserId]);
        row.TargetIdentifierDisplayNames.Should().Equal(["bob", string.Empty, "bob"]);
        row.TargetCount.Should().Be(3);
        registry.Reads.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task User_WhenIdentifierCaptureIsDisabled_ShouldSkipRegistryAndKeepTargetCount(bool multiple)
    {
        var userId = Guid.NewGuid().ToString();
        var registry = new RecordingRegistry(Connection(userId, "alice"));
        var (clients, metrics) = CreateClients(registry, includeTargetIdentifiers: false);

        var client = multiple ? clients.Users([userId, "offline"]) : clients.User(userId);
        await client.ReceiveTestMessage("a", "b");

        var row = GetSingleMetricRow(metrics);
        row.TargetIdentifiers.Should().BeEmpty();
        row.TargetIdentifierDisplayNames.Should().BeEmpty();
        row.TargetCount.Should().Be(multiple ? 2 : 1);
        registry.Reads.Should().Be(0);
    }

    private static (SignalRSendMetricsHubClients<ITestHubContract> Clients, SignalRSendMetrics Metrics) CreateClients(
        ISignalRConnectionRegistry registry,
        bool includeTargetIdentifiers)
    {
        var metrics = new SignalRSendMetrics(
            new TestMeterFactory(),
            Options.Create(new ModuleSignalROption
            {
                EnableSendMetrics = true,
                IncludeSendDiagnosticTargetIdentifiers = includeTargetIdentifiers
            }));

        var clients = new SignalRSendMetricsHubClients<ITestHubContract>(
            new TestHubClients(),
            metrics,
            "TestHub",
            registry);

        return (clients, metrics);
    }

    private static SignalRSendMetricInfo GetSingleMetricRow(SignalRSendMetrics metrics)
    {
        return metrics.GetSnapshot().Metrics.Single();
    }

    private static SignalRConnectionInfo Connection(string userId, string username) => new()
    {
        HubType = typeof(Hub),
        ConnectionId = $"conn-{username}",
        ClaimsPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(AuthorityClaimTypes.Username, username),
            new Claim(AuthorityClaimTypes.UserId, userId)
        ], "TestAuth"))
    };

    private sealed class RecordingRegistry(params SignalRConnectionInfo[] connections) : ISignalRConnectionRegistry
    {
        public int Reads { get; private set; }

        public IReadOnlyList<SignalRConnectionInfo> GetConnectionInfos()
        {
            Reads++;
            return connections;
        }

        public void AddConnection(Type hubType, string connectionId, ClaimsPrincipal claimsPrincipal) => throw new NotSupportedException();

        public void RemoveConnection(string connectionId) => throw new NotSupportedException();

        public SignalRConnectionInfo? GetConnectionInfo(string connectionId) => throw new NotSupportedException();
    }

    private sealed class TestHubClients : IHubClients<ITestHubContract>
    {
        public ITestHubContract All => new TestHubContract();

        public ITestHubContract AllExcept(IReadOnlyList<string> excludedConnectionIds) => new TestHubContract();

        public ITestHubContract Client(string connectionId) => new TestHubContract();

        public ITestHubContract Clients(IReadOnlyList<string> connectionIds) => new TestHubContract();

        public ITestHubContract Group(string groupName) => new TestHubContract();

        public ITestHubContract Groups(IReadOnlyList<string> groupNames) => new TestHubContract();

        public ITestHubContract GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new TestHubContract();

        public ITestHubContract User(string userId) => new TestHubContract();

        public ITestHubContract Users(IReadOnlyList<string> userIds) => new TestHubContract();
    }

    private sealed class TestHubContract : ITestHubContract
    {
        public Task ReceiveTestMessage(string user, string message) => Task.CompletedTask;
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        public void Dispose()
        {
        }

        Meter IMeterFactory.Create(MeterOptions options) => new(options.Name);
    }
}
