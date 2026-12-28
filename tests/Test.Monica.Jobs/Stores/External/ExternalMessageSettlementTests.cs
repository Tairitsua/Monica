using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Models;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Xunit;

namespace Test.Monica.JobScheduler.Stores.External;

public sealed partial class ExternalOutboxLeaseTests
{
    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task Inbox_RollbackAndOverlappingRetries_ShouldEnterHandlerOnceAfterRollback(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            using var host = CreateHost(fixture.Database, TimeProvider.System, new OutboxCommands(), false, inbox: true);
            await CreateOutboxSchemaAsync(host, token);
            await using var scope = host.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await using var subscription = await services.GetRequiredService<IEventBus>()
                .SubscribeAsync<SharedDeliveryNotice, ReceiptHandler>();
            var dispatcher = services.GetRequiredService<IEventReceiveDispatcher>();
            var factory = services.GetRequiredService<IEventMessageFactory>();
            var first = factory.Prepare(typeof(SharedDeliveryNotice), new SharedDeliveryNotice(3));
            var second = factory.Prepare(typeof(SharedDeliveryNotice), new SharedDeliveryNotice(1));
            var probe = services.GetRequiredService<ReceiptProbe>();
            Task Dispatch() => dispatcher.DispatchBatchAsync([first, second, first], subscription.Id, token);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Dispatch);
            Assert.Equal("rollback", error.Message);
            await using var db = await Factory(host).CreateDbContextAsync(token);
            Assert.Empty(await db.Set<InboxReceipt>().ToListAsync(token));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Dispatch()));
            Assert.Equal(2, probe.Calls);
            Assert.Equal([3, 1], probe.Payload);
            Assert.Equal(2, await db.Set<InboxReceipt>().CountAsync(token));
        });
    }

    public sealed class ReceiptProbe
    {
        public int Calls;
        public int[] Payload = [];
    }

    [Inbox("tests.receipt")]
    public sealed class ReceiptHandler(ReceiptProbe probe) : IBatchEventHandler<SharedDeliveryNotice>
    {
        public Task HandleBatchAsync(IReadOnlyList<SharedDeliveryNotice> events, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref probe.Calls) == 1) throw new InvalidOperationException("rollback");
            probe.Payload = events.Select(x => x.Index).ToArray();
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task Settlement_MixedResults_ShouldBackOffOnlyDefinitiveFailures(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            using var host = CreateHost(fixture.Database, TimeProvider.System, new OutboxCommands(), false,
                transport: new MixedTransport(), configureOutbox: options => options.DeliveryConcurrency = 3);
            await CreateOutboxSchemaAsync(host, token);
            await SeedDeliveryAsync(host, 3, token);
            Assert.Equal(1, await Dispatcher(host).DrainAsync(3, token));
            var rows = await ReadDeliveryAsync(host, token);
            Assert.NotNull(rows[0].DeliveredAtUtc);
            Assert.Null(rows[1].LeaseId);
            Assert.NotNull(rows[1].NextAttemptAtUtc);
            Assert.Contains("rejected", rows[1].LastError);
            Assert.NotNull(rows[2].LeaseId);
            Assert.NotNull(rows[2].LeaseUntilUtc);
            Assert.Null(rows[2].NextAttemptAtUtc);
            Assert.Contains("ambiguous", rows[2].LastError);
        });
    }

    private sealed class MixedTransport : IEventBatchTransport
    {
        public EventBatchLimits BatchLimits { get; } = new(3, 10000);
        public Task<EventSendResult> SendAsync(EventMessage message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Expected one native batch.");

        public Task<IReadOnlyList<EventSendResult>> SendBatchAsync(IReadOnlyList<EventMessage> messages,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<EventSendResult>>([EventSendResult.Accepted,
                EventSendResult.Failed(new IOException("rejected")), EventSendResult.Unknown(new IOException("ambiguous"))]);
    }
}
