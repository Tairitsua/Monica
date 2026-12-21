using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Results;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Application;

public sealed class ApplicationQueryTests
{
    [Fact]
    public async Task Send_WhenHttpVerbsVary_ShouldUseTransactionModeFromIntentOrMethod()
    {
        await using var app = await new QueryFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("Inherit", (await scope.Resolve<IOrderingQueryApi>().QueryGetAsync(new(), token)).Data);
        Assert.Equal("Inherit", (await scope.Resolve<IOrderingQueryApi>().PostAsync(new(), token)).Data);
        Assert.Equal("Automatic", (await scope.Resolve<IOrderingCommandApi>().CommandGetAsync(new(), token)).Data);
        Assert.Equal("Automatic", (await scope.Resolve<IOrderingQueryApi>().OverrideAsync(new(), token)).Data);
    }

    private sealed class QueryFactory : MonicaTestApplicationFactory<CommandHandlerStore>
    {
        protected override IEnumerable<System.Reflection.Assembly> TypeDiscoveryAssemblies =>
            [typeof(CommandHandlerStore).Assembly, typeof(global::ApplicationModel.Domain.DomainDeclaration).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
            builder.AddApplication();
            builder.AddAuthorization(auth => auth.AddPermissions("Testing", global::Monica.Core.Authorization.Models.PermissionScope.Application,
                p => p.Read("Testing.Identity")));
            builder.AddTestingOperations<ProbeManifest>();
            builder.AddExecutionPipeline()
                .AddBehavior<TransactionProbe<QueryGet>>()
                .AddBehavior<TransactionProbe<QueryPost>>()
                .AddBehavior<TransactionProbe<CommandGet>>()
                .AddBehavior<TransactionProbe<QueryOverride>>();
        }

    }

    private sealed class TransactionProbe<T> : IExecutionBehavior<T, Result<string>>
    {
        public Task<Result<string>> ExecuteAsync(ExecutionContext<T> context, ExecutionDelegate<Result<string>> next)
            => Task.FromResult(Result.Success(context.Descriptor.TransactionMode.ToString()));
    }
}
