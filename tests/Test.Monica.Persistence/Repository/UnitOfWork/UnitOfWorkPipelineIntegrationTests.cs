using Monica.Testing.Hosting;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.Repository.UnitOfWork.Abstractions;
using Xunit;

namespace Test.Monica.Repository.UnitOfWork;

public sealed class UnitOfWorkPipelineIntegrationTests
{
    [Fact]
    public async Task Operation_WhenCommandDeclaresInherit_ShouldJoinOnlyAnExistingUnitOfWork()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(UnitOfWorkPipelineIntegrationTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Repository"), monica =>
        {
            monica.AddUnitOfWork();
            monica.AddExecutionPipeline();
        });
        builder.Services.AddScoped<ReadQueryHandler>();
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var target = scope.ServiceProvider.GetRequiredService<ReadQueryHandler>();
        var pipeline = scope.ServiceProvider.GetRequiredService<IExecutionPipeline>();
        var descriptor = ExecutionDescriptor.ForOperation<ReadQuery, IUnitOfWork?>("Read", typeof(ReadQueryHandler),
            typeof(ReadQueryHandler).GetMethod(nameof(ReadQueryHandler.Handle))!, null, OperationIntent.Command);
        var input = new ReadQuery();
        var token = TestContext.Current.CancellationToken;
        Task<IUnitOfWork?> RunAsync() => pipeline.ExecuteAsync(descriptor, input, target, () => target.Handle(input, token), token);
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        Assert.Null(await RunAsync());
        await manager.RunAsync(async () =>
            Assert.Same(manager.Current, await RunAsync()),
            cancellationToken: TestContext.Current.CancellationToken);
    }

    public sealed record ReadQuery;

    private sealed class ReadQueryHandler(IUnitOfWorkManager manager)
    {
        [ExecutionTransaction(ExecutionTransactionMode.Inherit)]
        public Task<IUnitOfWork?> Handle(ReadQuery request, CancellationToken cancellationToken)
            => Task.FromResult(manager.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_WhenNoUnitOfWorkIsActive_ShouldStartOneOnlyForAutomatic(
        bool registerTransitively)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(UnitOfWorkPipelineIntegrationTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Repository"), monica =>
        {
            if (registerTransitively)
            {
                monica.AddModule<TransitiveUnitOfWorkModule, TransitiveUnitOfWorkModuleOption>();
            }
            else
            {
                monica.AddUnitOfWork();
            }
        });
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<IExecutionPipeline>();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var automaticSawAmbientScope = false;
        var inheritSawAmbientScope = false;

        await pipeline.ExecuteAsync(
            CreateDescriptor(ExecutionTransactionMode.Automatic),
            ExecutionUnit.Value,
            target: null,
            () =>
            {
                automaticSawAmbientScope = manager.Current is not null;
                return Task.CompletedTask;
            },
            cancellationToken);

        manager.Current.Should().BeNull();

        await pipeline.ExecuteAsync(
            CreateDescriptor(ExecutionTransactionMode.Inherit),
            ExecutionUnit.Value,
            target: null,
            () =>
            {
                inheritSawAmbientScope = manager.Current is not null;
                return Task.CompletedTask;
            },
            cancellationToken);

        automaticSawAmbientScope.Should().BeTrue();
        inheritSawAmbientScope.Should().BeFalse();
        manager.Current.Should().BeNull();
    }

    private static ExecutionDescriptor CreateDescriptor(ExecutionTransactionMode transactionMode)
    {
        return ExecutionDescriptor.ForMethod<ExecutionUnit, ExecutionUnit>(
            new ExecutionPoint("test.unit-of-work-selection"),
            typeof(UnitOfWorkPipelineIntegrationTests),
            entryMethod: null,
            isBusinessOperation: true,
            transactionMode: transactionMode);
    }

    public sealed class TransitiveUnitOfWorkModule : MonicaModule<TransitiveUnitOfWorkModuleOption>
    {
        public override void Describe(ModuleDescriptor module)
        {
            module.Require<ModuleUnitOfWork>();
        }
    }

    public sealed class TransitiveUnitOfWorkModuleOption : ModuleOptions<TransitiveUnitOfWorkModule>;
}
