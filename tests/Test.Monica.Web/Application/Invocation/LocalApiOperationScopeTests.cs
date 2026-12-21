using Monica.Core.Identity;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Authority.Identity.Services;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Services;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;
using Xunit;

namespace Test.Monica.Application.Invocation;

public sealed class LocalApiOperationScopeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Shared_WhenNonTransactionalJobCallsCommands_ShouldOwnEachScopeAndCommitSeparately(
        bool application, bool failSecond)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var identity = app.Services.GetRequiredService<CallerPrincipalScope>().Use(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "job-caller")], "test")));
        var callerScope = caller.Resolve<TransactionScope>();
        var manager = caller.Resolve<IUnitOfWorkManager>();
        var ledger = app.Services.GetRequiredService<TransactionLedger>();
        var commands = caller.Resolve<IOrderingCommandApi>();
        await RunJobAsync(caller, async ct =>
        {
            var context = app.Services.GetRequiredService<ExecutionScopeContext>();
            var parent = context.Services;
            var first = await commands.TransactionChildAsync(new(), ct);
            Assert.Equal(ResultStatus.Ok, first.Status);
            Assert.Equal("job-caller", first.Data!.User);
            Assert.Equal(first.Data.ScopeId, first.Data.GrandchildScopeId);
            Assert.NotEqual(callerScope.Id, first.Data.ScopeId);
            Assert.True(Assert.Single(ledger.ChildExecutions).Scope.IsDisposed);
            Assert.Same(parent, context.Services);
            Assert.Null(manager.Current);

            var second = await commands.TransactionChildAsync(new(Fail: failSecond), ct);
            Assert.Equal(failSecond ? ResultStatus.BadRequest : ResultStatus.Ok, second.Status);
            Assert.Equal(2, ledger.ChildExecutions.Count);
            Assert.NotEqual(ledger.ChildExecutions[0].Scope.Id, ledger.ChildExecutions[1].Scope.Id);
            Assert.All(ledger.ChildExecutions, execution =>
            {
                Assert.True(execution.Scope.IsDisposed);
                Assert.Equal(ct, execution.Token);
            });
            Assert.Equal("job-caller", ledger.ChildUser);
            Assert.False(callerScope.IsDisposed);
            Assert.Same(parent, context.Services);
            Assert.False(caller.Resolve<IExecutionTransaction>().IsOperationActive);
        });
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
            Assert.Equal(2, await db.Entries.CountAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenNonTransactionalJobCallsQueries_ShouldUseFreshScopesWithoutTransactions(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var queries = caller.Resolve<IOrderingQueryApi>();
        await RunJobAsync(caller, async ct =>
        {
            var first = await queries.TransactionScopeAsync(new(), ct);
            var second = await queries.TransactionScopeAsync(new(), ct);
            Assert.Equal(ResultStatus.Ok, first.Status);
            Assert.Equal(ResultStatus.Ok, second.Status);
            Assert.NotEqual(first.Data, second.Data);
            Assert.NotEqual(caller.Resolve<TransactionScope>().Id, first.Data);
            var read = await caller.Resolve<IOrderingQueryApi>().ReadTransactionAsync(new(), ct);
            Assert.Equal(ResultStatus.Ok, read.Status);
            Assert.False(read.Data!.HasTransaction);
            Assert.Null(caller.Resolve<IUnitOfWorkManager>().Current);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenNestedCallThrowsWithoutParentTransaction_ShouldPropagateAndAllowNextOperation(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        await RunJobAsync(caller, async ct =>
        {
            var context = app.Services.GetRequiredService<ExecutionScopeContext>();
            var parent = context.Services;
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => caller.Resolve<IOrderingQueryApi>()
                .ReadTransactionAsync(new(Fault: QueryFault.Exception), ct));
            Assert.Equal("Query execution failed.", exception.Message);
            Assert.Same(parent, context.Services);
            var next = await caller.Resolve<IOrderingCommandApi>().TransactionChildAsync(new(), ct);
            Assert.Equal(ResultStatus.Ok, next.Status);
        });
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenNestedCallCancelsWithoutParentTransaction_ShouldRestoreCallerAndAllowNextOperation(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        app.Services.GetRequiredService<TransactionLedger>().ChildCancellation = cancellation;
        await RunJobAsync(caller, async ct =>
        {
            var context = app.Services.GetRequiredService<ExecutionScopeContext>();
            var parent = context.Services;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.Resolve<IOrderingQueryApi>()
                .TransactionScopeAsync(new(Cancel: true), cancellation.Token));
            Assert.Same(parent, context.Services);
            Assert.Null(caller.Resolve<IExecutionTransaction>().FirstFailure);
            var next = await caller.Resolve<IOrderingCommandApi>().TransactionChildAsync(new(), ct);
            Assert.Equal(ResultStatus.Ok, next.Status);
        });
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Shared_WhenLogicalUnitOfWorkHasNoDatabaseYet_ShouldJoinAndRespectItsOutcome(bool application, bool failParent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var boundary = caller.Resolve<IExecutionTransaction>();
        var result = await caller.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            Assert.True(boundary.IsOperationActive);
            Assert.False(boundary.IsActive);
            var child = await caller.Resolve<IOrderingCommandApi>().TransactionChildAsync(new(), token);
            Assert.Equal(ResultStatus.Ok, child.Status);
            Assert.Equal(caller.Resolve<TransactionScope>().Id, child.Data!.ScopeId);
            Assert.Equal(child.Data.ScopeId, child.Data.GrandchildScopeId);
            Assert.True(boundary.IsActive);
            Assert.False(Assert.Single(app.Services.GetRequiredService<TransactionLedger>().ChildExecutions).Scope.IsDisposed);
            return failParent ? Result.Failure("Parent rejected after enlistment.") : Result.Success();
        }, new UnitOfWorkScopeOptions([]), token);
        Assert.Equal(failParent ? ResultStatus.BadRequest : ResultStatus.Ok, result.Status);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
            Assert.Equal(1, await db.Entries.CountAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenCallFailsBeforeDatabaseEnlistment_ShouldRemainHealthyWhenCaught(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancellation.CancelAsync();
        var boundary = caller.Resolve<IExecutionTransaction>();
        await caller.Resolve<IUnitOfWorkManager>()
            .RunAsync(async () =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.Resolve<IOrderingCommandApi>()
                    .TransactionChildAsync(new(), cancellation.Token));
                Assert.Null(boundary.FirstFailure);
                Assert.True(boundary.IsOperationActive);
                Assert.False(boundary.IsActive);
                Assert.Same(caller.ServiceProvider,
                    app.Services.GetRequiredService<ExecutionScopeContext>().GetActiveUnitOfWorkServices());
            }, new UnitOfWorkScopeOptions([]), token);
        Assert.Equal(0, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalCall_WhenCallbackCancelsRequest_ShouldReportCommittedFailureWithoutReplaying(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ledger = caller.Resolve<TransactionLedger>();
        ledger.AfterChildCommit = () =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        var result = await caller.Resolve<IOrderingCommandApi>().TransactionChildAsync(new(), cancellation.Token);

        Assert.Equal(ResultStatus.InternalError, result.Status);
        Assert.True(result.TryGetError(JsonSerializerOptions.Web, out var error));
        Assert.Equal(ResultErrorCodes.TransactionPostCommitFailed, error.Code);
        Assert.NotEmpty(error.TraceId);
        Assert.Equal(1, ledger.ChildCalls);
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) =>
            Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_AfterCommit_ShouldStartFreshWorkOnlyWithinTheCallback(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        var commands = caller.Resolve<IOrderingCommandApi>();
        var manager = caller.Resolve<IUnitOfWorkManager>();
        await manager.RunAsync(() =>
        {
            manager.Current!.OnCommitted(async () =>
            {
                var child = await commands.TransactionChildAsync(new(), token);
                Assert.Equal(ResultStatus.Ok, child.Status);
                Assert.NotEqual(caller.Resolve<TransactionScope>().Id, child.Data!.ScopeId);
                Assert.Equal(child.Data.ScopeId, child.Data.GrandchildScopeId);
            });
            return Task.CompletedTask;
        }, new UnitOfWorkScopeOptions([typeof(TransactionPrimaryContext)]), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => commands.TransactionChildAsync(new(), token));
        await app.VerifyAsync<TransactionPrimaryContext>(async (db, ct) => Assert.Single(await db.Entries.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenCallerReusesCompletedUnitOfWork_ShouldRejectBeforeStartingAnotherOperation(bool application)
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OperationScopeFactory(application).CreateAsync(cancellationToken: token);
        await using var caller = app.CreateScope(token);
        await caller.Resolve<IUnitOfWorkManager>().RunAsync(() => Task.CompletedTask, new UnitOfWorkScopeOptions([]), token);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => caller.Resolve<IOrderingCommandApi>()
            .TransactionChildAsync(new(), token));
        Assert.Contains("operation scope has ended", exception.Message);
        Assert.Equal(0, app.Services.GetRequiredService<TransactionLedger>().ChildCalls);
    }

    private static Task RunJobAsync(MonicaTestScope caller, Func<CancellationToken, Task> work)
    {
        caller.Resolve<ScriptedRecurringJob>().Work = work;
        return new JobExecutor().ExecuteRecurringJobAsync(new JobExecutionContext
        {
            InstanceId = "scope-test",
            ServiceProvider = caller.ServiceProvider,
            JobType = typeof(ScriptedRecurringJob),
            CancellationToken = caller.CancellationToken
        });
    }

    private sealed class OperationScopeFactory(bool application) : TransactionFactory(application: application)
    {
        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped<ScriptedRecurringJob>();
        }
    }

    private sealed class ScriptedRecurringJob : IRecurringJob
    {
        public required Func<CancellationToken, Task> Work { private get; set; }
        public Task ExecuteAsync(CancellationToken cancellationToken) => Work(cancellationToken);
    }
}
