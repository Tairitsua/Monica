using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Test.Monica.Application.Domains.Testing.Contracts;
using Xunit;

namespace Test.Monica.Application;

// Activity listeners subscribe process-wide. Other tests must not sample the disabled cases.
[CollectionDefinition(OperationsListenerCollection.Name, DisableParallelization = true)]
public sealed class OperationsListenerCollection
{
    public const string Name = "Operation activity listeners";
}

[Collection(OperationsListenerCollection.Name)]
public sealed class OperationResultValidationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneQuery_ShouldRejectInvalidStatusAndReturnDefinedFailure(bool sampled)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var api = scope.Resolve<IOrderingQueryApi>();
        using var listener = Listen(sampled, new());

        var invalid = await api.ReadTransactionAsync(new(ResultStatus.Unknown), token);
        Assert.Equal(ResultStatus.InternalError, invalid.Status);
        var rejection = await api.ReadTransactionAsync(new(ResultStatus.BadGateway), token);
        Assert.Equal(ResultStatus.BadGateway, rejection.Status);
    }

    [Theory]
    [InlineData(false, ResultStatus.Unknown)]
    [InlineData(true, ResultStatus.Unknown)]
    [InlineData(false, (ResultStatus)460)]
    [InlineData(true, (ResultStatus)460)]
    public async Task SharedQuery_WhenStatusIsInvalid_ShouldThrowAndRollBackUncaughtFailure(bool sampled, ResultStatus status)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        var activities = new ConcurrentQueue<Activity>();
        using var listener = Listen(sampled, activities);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RunAsync(async () =>
        {
            scope.Resolve<TransactionPrimaryContext>().Entries.Add(new OperationEntry { Name = "before invalid query" });
            await manager.Current!.FlushAsync(token);
            await scope.Resolve<IOrderingQueryApi>().ReadTransactionAsync(new(status), token);
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token));

        Assert.Contains($"Result status {status} is not a supported outcome", error.Message);
        if (sampled)
        {
            var activity = Assert.Single(activities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal(typeof(InvalidOperationException).FullName, activity.GetTagItem("error.type"));
        }
        else Assert.Empty(activities);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Empty(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Command_WhenStatusIsInvalid_ShouldFailBeforeCommit(bool sampled)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new TransactionFactory().CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        using var listener = Listen(sampled, new());

        var result = await scope.Resolve<IOrderingCommandApi>().TransactionChildAsync(new(InvalidResult: true), token);

        Assert.Equal(ResultStatus.InternalError, result.Status);
        await app.VerifyAsync<TransactionSecondaryContext>(async (db, ct) => Assert.Empty(await db.Entries.ToListAsync(ct)), token);
    }

    private static ActivityListener Listen(bool sampled, ConcurrentQueue<Activity> activities)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationExecutionPoints.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                sampled ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = activities.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
