using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Results;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;
using Monica.Core.Execution;
using Monica.Core.Mediator;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Application;

public sealed class ApplicationQueryTests
{
    [Fact]
    public async Task Send_WhenQueryUsesGetOrPost_ShouldBeReadOnlyUnlessHandlerOverrides()
    {
        await using var app = await new QueryFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;
        var queries = scope.Resolve<ITestingQueryApi>();
        Assert.Equal("None", (await queries.Get(new QueryGet(), token)).Data);
        Assert.Equal("None", (await queries.Post(new QueryPost(), token)).Data);
        Assert.Equal("Automatic", (await scope.Resolve<ITestingCommandApi>().Get(new CommandGet(), token)).Data);
        Assert.Equal("Automatic", (await queries.Override(new QueryOverride(), token)).Data);
    }

    private sealed class QueryFactory : MonicaTestApplicationFactory<CommandHandlerStore>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
            builder.AddApplication();
            builder.AddAuthorization(auth => auth.AddPermissions("Testing", global::Monica.Core.Authorization.Models.PermissionScope.Application,
                p => p.Read("Testing.Identity")));
            builder.AddApiClient().ConfigDomainInfoProvider(new TestingRpcDomains()).UseLocalTransport();
            builder.AddExecutionPipeline()
                .AddBehavior<TransactionProbe<QueryGet>>()
                .AddBehavior<TransactionProbe<QueryPost>>()
                .AddBehavior<TransactionProbe<CommandGet>>()
                .AddBehavior<TransactionProbe<QueryOverride>>();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddTransient<IRequestHandler<QueryGet, Result<string>>, Handler<QueryGet>>();
            services.AddTransient<IRequestHandler<QueryPost, Result<string>>, Handler<QueryPost>>();
            services.AddTransient<IRequestHandler<CommandGet, Result<string>>, Handler<CommandGet>>();
            services.AddTransient<IRequestHandler<QueryOverride, Result<string>>, OverrideHandler>();
        }
    }

    private sealed class Handler<T> : IRequestHandler<T, Result<string>> where T : IRequest<Result<string>>
    {
        public Task<Result<string>> Handle(T request, CancellationToken cancellationToken) => Task.FromResult(Result.Success("handled"));
    }

    private sealed class OverrideHandler : IRequestHandler<QueryOverride, Result<string>>
    {
        [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
        public Task<Result<string>> Handle(QueryOverride request, CancellationToken cancellationToken) => Task.FromResult(Result.Success("handled"));
    }

    private sealed class TransactionProbe<T> : IExecutionBehavior<T, Result<string>>
    {
        public Task<Result<string>> ExecuteAsync(ExecutionContext<T> context, ExecutionDelegate<Result<string>> next)
            => Task.FromResult(Result.Success(context.Descriptor.TransactionMode.ToString()));
    }
}
