using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Test.Monica.Repository.Persistence;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

public sealed class ExecutionTransactionPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_WhenMethodRequiresIsolation_ShouldUseItOrRejectIncompatibleNestedRequirements(bool incompatible)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new TransactionPolicyFactory().CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);
        if (!incompatible)
        {
            Assert.Equal(System.Data.IsolationLevel.Serializable,
                await Run(scope.Resolve<IExecutionPipeline>(), scope.Resolve<RequiredIsolationHandler>().Handle, new RequiredIsolation(), token));
            return;
        }
        await scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IUnitOfWorkManager>().RunAsync(
                () => throw new Xunit.Sdk.XunitException("An incompatible nested transaction must not execute."),
                new UnitOfWorkScopeOptions(IsolationLevel: System.Data.IsolationLevel.RepeatableRead), token));
            Assert.Null(scope.Resolve<IUnitOfWorkManager>().Current!.FirstFailure);
        }, new UnitOfWorkScopeOptions(IsolationLevel: System.Data.IsolationLevel.Serializable), token);
    }

    private static Task<TResult> Run<TInput, TResult>(IExecutionPipeline pipeline,
        Func<TInput, CancellationToken, Task<TResult>> method, TInput input, CancellationToken token)
    {
        var descriptor = ExecutionDescriptor.ForOperation<TInput, TResult>(method.Method.DeclaringType!.Name,
            method.Method.DeclaringType, method.Method, null, OperationIntent.Command);
        return pipeline.ExecuteAsync(descriptor, input, method.Target, () => method(input, token), token);
    }

    private sealed record RequiredIsolation;

    private sealed class RequiredIsolationHandler(TestRepositoryDbContext db, IUnitOfWorkManager manager)
    {
        [ExecutionTransaction(ExecutionTransactionMode.Automatic, IsolationLevel = System.Data.IsolationLevel.Serializable)]
        public Task<System.Data.IsolationLevel> Handle(RequiredIsolation request, CancellationToken cancellationToken)
            => manager.RunAsync(() => Task.FromResult(db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel),
                new UnitOfWorkScopeOptions(IsolationLevel: System.Data.IsolationLevel.Serializable), cancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_WhenMethodDeclaresInherit_ShouldPersistOnlyThroughEnclosingUnitOfWork(bool enclosing)
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new TransactionPolicyFactory().CreateAsync(cancellationToken: token);
        bool sawEnclosingUnitOfWork;

        if (enclosing)
        {
            sawEnclosingUnitOfWork = await application.ExecuteAsync(
                scope => Run(scope.Resolve<IExecutionPipeline>(), scope.Resolve<StageWriteHandler>().Handle, new StageWriteRequest("enclosing"), token),
                cancellationToken: token);
        }
        else
        {
            await using var scope = application.CreateScope(token);
            sawEnclosingUnitOfWork = await Run(scope.Resolve<IExecutionPipeline>(), scope.Resolve<StageWriteHandler>().Handle, new StageWriteRequest("uncommitted"), token);
        }

        Assert.Equal(enclosing, sawEnclosingUnitOfWork);
        await application.VerifyAsync<TestRepositoryDbContext>(async (db, cancellationToken) =>
        {
            var rows = await db.HardDeleteRows.ToListAsync(cancellationToken);
            if (enclosing)
            {
                Assert.Equal("enclosing", Assert.Single(rows).Title);
            }
            else
            {
                Assert.Empty(rows);
            }
        }, token);
    }

    [Fact]
    public async Task Send_WhenInheritCommandJoinsReadOnlyRoot_ShouldRejectBeforeStagingChanges()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new TransactionPolicyFactory().CreateAsync(cancellationToken: token);
        await application.ExecuteAsync(async scope =>
        {
            var pipeline = scope.Resolve<IExecutionPipeline>();
            var handler = scope.Resolve<StageWriteHandler>();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Run(pipeline, handler.Handle, new StageWriteRequest("rejected"), token));

            Assert.False(scope.Resolve<TestRepositoryDbContext>().ChangeTracker.HasChanges());
            Assert.Null(scope.Resolve<IUnitOfWorkManager>().Current!.FirstFailure);
        }, new UnitOfWorkScopeOptions(IsReadOnly: true), token);
    }

    private sealed record StageWriteRequest(string Title);

    private sealed class StageWriteHandler(
        IRepository<HardDeleteRow> repository,
        IUnitOfWorkManager manager)
    {
        [ExecutionTransaction(ExecutionTransactionMode.Inherit)]
        public Task<bool> Handle(StageWriteRequest request, CancellationToken cancellationToken)
        {
            repository.Add(new HardDeleteRow { Title = request.Title });
            return Task.FromResult(manager.Current is not null);
        }
    }

    private sealed class TransactionPolicyFactory : MonicaTestApplicationFactory<StageWriteHandler>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Repository");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddRepository()
                .AddRepositoryDbContext<TestRepositoryDbContext>((_, options) => options.UseSqlite("Data Source=unused"));
            builder.AddExecutionPipeline();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddScoped<StageWriteHandler>();
            services.AddScoped<RequiredIsolationHandler>();
            services.UseTestDatabase<TestRepositoryDbContext>();
        }
    }
}
