using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Xunit;

namespace Test.Monica.Core.Execution;

public sealed class OperationPipelineTests
{
    [Theory]
    [InlineData(true, OperationIntent.Command, false)]
    [InlineData(false, OperationIntent.Query, false)]
    [InlineData(false, OperationIntent.Command, true)]
    public async Task Execute_WhenBound_ShouldUseOnlyThePrivateKeyAndCurrentScope(
        bool registerFirst, OperationIntent intent, bool shortCircuit)
    {
        var binding = new OperationExecutionBinding<Target, Input, Guid>("Test.Read",
            typeof(Target).GetMethod(nameof(Target.Read))!, null, intent,
            args => (Input)args[0]!, (target, input, ct) => target.Read(input, ct));
        var builder = Host.CreateApplicationBuilder();
        if (registerFirst) binding.Register(builder.Services);
        builder.AddMonicaWithTestDiscovery(typeof(OperationPipelineTests).Assembly,
            TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica => monica.AddExecutionPipeline().AddBehavior<Observe>());
        builder.Services.AddScoped<Marker>();
        if (!registerFirst) binding.Register(builder.Services);
        using var host = builder.Build();
        await using var first = host.Services.CreateAsyncScope();
        await using var second = host.Services.CreateAsyncScope();
        foreach (var provider in new[] { first.ServiceProvider, second.ServiceProvider })
        {
            Assert.Null(provider.GetService<Target>());
            var marker = provider.GetRequiredService<Marker>();
            var id = Guid.NewGuid();
            var result = await binding.ExecuteAsync(provider, [new Input(shortCircuit)], TestContext.Current.CancellationToken, id);
            Assert.Equal(shortCircuit ? Guid.Empty : marker.Id, result);
            Assert.Equal(!shortCircuit, marker.Called);
            Assert.Equal(id, marker.Invocation);
            Assert.Equal(intent, marker.Descriptor!.Intent);
            Assert.Equal(ApplicationExecutionPoints.Operation, marker.Descriptor.Point);
            Assert.Equal(intent == OperationIntent.Query, marker.Descriptor.IsReadOnly);
            Assert.Equal(intent == OperationIntent.Query ? ExecutionTransactionMode.Inherit : ExecutionTransactionMode.Automatic,
                marker.Descriptor.TransactionMode);
        }
        Assert.NotEqual(first.ServiceProvider.GetRequiredService<Marker>().Id, second.ServiceProvider.GetRequiredService<Marker>().Id);
    }

    [Fact]
    public async Task Execute_WhenSampledWithoutManifestEntry_ShouldSkipOptionalTagsAndInvokeTarget()
    {
        var binding = new OperationExecutionBinding<Target, Input, Guid>("Test.Read",
            typeof(Target).GetMethod(nameof(Target.Read))!, null, OperationIntent.Query,
            args => (Input)args[0]!, (target, input, ct) => target.Read(input, ct));
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(OperationPipelineTests).Assembly,
            TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica => monica.AddExecutionPipeline());
        var model = Substitute.For<IApplicationModel>();
        model.Operations.Returns(new Dictionary<string, ApplicationOperationDefinition>());
        model.GetOperation("Test.Read").Returns(_ => throw new InvalidOperationException("Unknown operation."));
        builder.Services.AddSingleton(model);
        builder.Services.AddScoped<Marker>();
        binding.Register(builder.Services);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationExecutionPoints.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        var result = await binding.ExecuteAsync(scope.ServiceProvider, [new Input(false)], TestContext.Current.CancellationToken);

        Assert.Equal(scope.ServiceProvider.GetRequiredService<Marker>().Id, result);
    }

    [Theory]
    [InlineData(nameof(Target.ReadTransaction), OperationIntent.Query, ExecutionTransactionMode.Automatic)]
    [InlineData(nameof(Target.Orchestrate), OperationIntent.Command, ExecutionTransactionMode.Inherit)]
    public void Descriptor_WhenOverridden_ShouldKeepDeclaredIntent(string name, OperationIntent intent, ExecutionTransactionMode mode)
    {
        var descriptor = ExecutionDescriptor.ForOperation<Input, Guid>(name, typeof(Target),
            typeof(Target).GetMethod(name)!, null, intent);
        Assert.Equal(mode, descriptor.TransactionMode);
        Assert.Equal(intent == OperationIntent.Query, descriptor.IsReadOnly);
    }

    private sealed record Input(bool ShortCircuit);
    private sealed class Marker
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal bool Called { get; set; }
        internal Guid Invocation { get; set; }
        internal ExecutionDescriptor? Descriptor { get; set; }
    }

    private sealed class Target(Marker marker)
    {
        public Task<Guid> Read(Input input, CancellationToken cancellationToken)
        {
            marker.Called = true;
            return Task.FromResult(marker.Id);
        }

        [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
        public Task<Guid> ReadTransaction(Input input, CancellationToken token) => Read(input, token);
        [ExecutionTransaction(ExecutionTransactionMode.Inherit)]
        public Task<Guid> Orchestrate(Input input, CancellationToken token) => Read(input, token);
    }

    private sealed class Observe(Marker marker) : IExecutionBehavior<Input, Guid>
    {
        public Task<Guid> ExecuteAsync(ExecutionContext<Input> context, ExecutionDelegate<Guid> next)
        {
            marker.Invocation = context.InvocationId;
            marker.Descriptor = context.Descriptor;
            return context.Input.ShortCircuit ? Task.FromResult(Guid.Empty) : next();
        }
    }
}
