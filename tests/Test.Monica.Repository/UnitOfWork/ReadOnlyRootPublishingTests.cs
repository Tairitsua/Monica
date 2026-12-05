using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.EventBus.Abstractions;
using Monica.Repository.Outbox.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Test.Monica.Repository.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

/// <summary>
/// A read-only root never drains domain events or saves Outbox rows, so every publication entry must reject it
/// instead of discarding the message. Only the root's options decide.
/// </summary>
public sealed class ReadOnlyRootPublishingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static UnitOfWorkScopeOptions ReadOnlyRoot => new(IsReadOnly: true);

    [Fact]
    public async Task Enqueue_WhenRootIsReadOnly_ShouldRejectBeforeHandling()
    {
        var seen = new List<string>();
        await using var app = await new RepositoryScenarioFactory(configure: services =>
        {
            services.AddSingleton(seen);
            services.AddScoped<IDomainEventHandler<Effect>, EffectHandler>();
        }).CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope =>
        {
            scope.Resolve<IDomainEventQueue>().Enqueue(new Effect());
            return Task.CompletedTask;
        }, ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        Assert.Empty(seen);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(0, await db.HardDeleteRows.CountAsync(ct)), Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publish_WhenRootIsReadOnly_ShouldRejectBeforeStaging(bool local)
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(scope => local
            ? scope.Resolve<ILocalEventBus>().PublishAsync(new LocalNotice("dropped"), cancellationToken: Token)
            : scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("dropped"), cancellationToken: Token),
            ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Fact]
    public async Task Enqueue_WhenReadOnlyParticipantJoinsWritableRoot_ShouldDrainAtRoot()
    {
        var seen = new List<string>();
        await using var app = await new RepositoryScenarioFactory(configure: services =>
        {
            services.AddSingleton(seen);
            services.AddScoped<IDomainEventHandler<Effect>, EffectHandler>();
        }).CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(scope => scope.Resolve<IUnitOfWorkManager>().RunAsync(() =>
        {
            scope.Resolve<IDomainEventQueue>().Enqueue(new Effect());
            return Task.CompletedTask;
        }, ReadOnlyRoot, Token), cancellationToken: Token);
        Assert.Equal(["handled"], seen);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Equal(1, await db.HardDeleteRows.CountAsync(ct)), Token);
    }

    [Fact]
    public async Task Publish_WhenReadOnlyParticipantJoinsWritableRoot_ShouldCommitWithRoot()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        await app.ExecuteAsync(scope => scope.Resolve<IUnitOfWorkManager>().RunAsync(
            () => scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("nested"), cancellationToken: Token),
            ReadOnlyRoot, Token), cancellationToken: Token);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Single(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Fact]
    public async Task Publish_WhenWritableParticipantJoinsReadOnlyRoot_ShouldStillReject()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(
            scope => scope.Resolve<IUnitOfWorkManager>().RunAsync(
                () => scope.Resolve<IDistributedEventBus>().PublishAsync(new IntegrationNotice("nested"), cancellationToken: Token)),
            ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct)), Token);
    }

    [Fact]
    public async Task FlushAsync_WhenReadOnlyRootRaisesEntityProjections_ShouldRejectBeforeWriting()
    {
        await using var app = await new RepositoryScenarioFactory().CreateAsync(cancellationToken: Token);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => app.ExecuteAsync(async scope =>
        {
            scope.Resolve<TestRepositoryDbContext>().SoftDeleteRows.Add(new SoftDeleteAuditRow { Title = "rejected" });
            await scope.Resolve<IUnitOfWorkManager>().Current!.FlushAsync(Token);
        }, ReadOnlyRoot, Token));
        Assert.Contains("read-only root", rejected.Message);
        await app.VerifyAsync<TestRepositoryDbContext>(async (db, ct) =>
        {
            Assert.Empty(await db.SoftDeleteRows.ToListAsync(ct));
            Assert.Empty(await db.Set<OutboxMessage>().ToListAsync(ct));
        }, Token);
    }

    public sealed record Effect;

    private sealed class EffectHandler(TestRepositoryDbContext db, List<string> seen) : IDomainEventHandler<Effect>
    {
        public Task HandleAsync(Effect domainEvent, CancellationToken cancellationToken)
        {
            seen.Add("handled");
            db.Add(new HardDeleteRow { Title = "effect" });
            return Task.CompletedTask;
        }
    }
}
