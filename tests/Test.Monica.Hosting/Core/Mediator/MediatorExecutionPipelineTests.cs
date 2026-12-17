using Monica.Testing.Hosting;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Execution;
using Monica.Core.Mediator;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Mediator;

public sealed class MediatorExecutionPipelineTests
{
    [Fact]
    public async Task Send_WhenHandlerMethodDeclaresNone_ShouldSkipAutomaticTransaction()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddTransient<IRequestHandler<OrchestrationRequest, string>, OrchestrationHandler>();
        builder.AddMonicaWithTestDiscovery(typeof(MediatorExecutionPipelineTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica =>
        {
            monica.AddMediator();
            monica.AddExecutionPipeline()
                .AddBehavior<TransactionModeBehavior<OrchestrationRequest>>();
        });
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        (await mediator.Send(new OrchestrationRequest(), TestContext.Current.CancellationToken))
            .Should().Be(nameof(ExecutionTransactionMode.None));
    }

    private sealed record OrchestrationRequest : IRequest<string>;

    private sealed class OrchestrationHandler : IRequestHandler<OrchestrationRequest, string>
    {
        [ExecutionTransaction(ExecutionTransactionMode.None)]
        public Task<string> Handle(OrchestrationRequest request, CancellationToken cancellationToken) => Task.FromResult("handled");
    }

    private sealed class TransactionModeBehavior<TRequest> : IExecutionBehavior<TRequest, string>
    {
        public Task<string> ExecuteAsync(ExecutionContext<TRequest> context, ExecutionDelegate<string> next)
            => Task.FromResult(context.Descriptor.TransactionMode.ToString());
    }

    [Fact]
    public async Task Send_ShouldExecuteHandlerThroughMediatorPointInTheSameScope()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<ScopeIdentity>();
        builder.Services.AddTransient<IRequestHandler<TestRequest, string>, TestHandler>();
        builder.AddMonicaWithTestDiscovery(typeof(MediatorExecutionPipelineTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica =>
        {
            monica.AddMediator();
            monica.AddExecutionPipeline().AddBehavior<MediatorBehavior>(
                descriptorFilter: descriptor => descriptor.Point == MediatorExecutionPoints.Request,
                lifetime: ServiceLifetime.Scoped);
        });

        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var expectedIdentity = scope.ServiceProvider.GetRequiredService<ScopeIdentity>().Value;

        var response = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new TestRequest("input"), TestContext.Current.CancellationToken);

        response.Should().Be($"{expectedIdentity}:input");
    }

    [Fact]
    public async Task Send_WhenExecutionBehaviorShortCircuits_ShouldNotInvokeHandler()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<HandlerInvocationCounter>();
        builder.Services.AddTransient<IRequestHandler<ShortCircuitRequest, string>, ShortCircuitHandler>();
        builder.AddMonicaWithTestDiscovery(typeof(MediatorExecutionPipelineTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica =>
        {
            monica.AddMediator();
            monica.AddExecutionPipeline().AddBehavior<ShortCircuitBehavior>(
                descriptorFilter: descriptor => descriptor.Point == MediatorExecutionPoints.Request);
        });

        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var response = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new ShortCircuitRequest(), TestContext.Current.CancellationToken);

        response.Should().Be("short-circuited");
        host.Services.GetRequiredService<HandlerInvocationCounter>().Value.Should().Be(0);
    }

    [Fact]
    public async Task Send_WhenOnlyMediatorIsEnabled_ShouldActivateDirectRequestHandler()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(MediatorExecutionPipelineTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options
                .ExcludeDefault()
                .Add(typeof(MediatorExecutionPipelineTests).Assembly));
            monica.AddMediator();
        });
        using var host = builder.Build();

        Assert.NotSame(host.Services.GetRequiredService<DiscoveredHandler>(), host.Services.GetRequiredService<DiscoveredHandler>());
        Assert.IsType<DiscoveredHandler>(host.Services.GetRequiredService<IRequestHandler<DiscoveredRequest, string>>());
        var response = await host.Services
            .GetRequiredService<IMediator>()
            .Send(new DiscoveredRequest("standalone"), TestContext.Current.CancellationToken);

        response.Should().Be("standalone");
    }

    private sealed record TestRequest(string Value) : IRequest<string>;

    private sealed record ShortCircuitRequest : IRequest<string>;

    private sealed record DiscoveredRequest(string Value) : IRequest<string>;

    private sealed class ScopeIdentity
    {
        public Guid Value { get; } = Guid.NewGuid();
    }

    private sealed class HandlerInvocationCounter
    {
        public int Value;
    }

    private sealed class TestHandler(ScopeIdentity identity) : IRequestHandler<TestRequest, string>
    {
        public Task<string> Handle(TestRequest request, CancellationToken cancellationToken)
        {
            return Task.FromResult($"{identity.Value}:{request.Value}");
        }
    }

    private sealed class ShortCircuitHandler(HandlerInvocationCounter counter)
        : IRequestHandler<ShortCircuitRequest, string>
    {
        public Task<string> Handle(ShortCircuitRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref counter.Value);
            return Task.FromResult("handler");
        }
    }

    private sealed class DiscoveredHandler : IRequestHandler<DiscoveredRequest, string>
    {
        public Task<string> Handle(DiscoveredRequest request, CancellationToken cancellationToken)
        {
            return Task.FromResult(request.Value);
        }
    }

    private sealed class MediatorBehavior(ScopeIdentity identity)
        : IExecutionBehavior<TestRequest, string>
    {
        public async Task<string> ExecuteAsync(
            ExecutionContext<TestRequest> context,
            ExecutionDelegate<string> next)
        {
            context.Descriptor.Point.Should().Be(MediatorExecutionPoints.Request);
            context.Descriptor.TransactionMode.Should().Be(ExecutionTransactionMode.Automatic);
            context.Target.Should().BeOfType<TestHandler>();
            var result = await next();
            result.Should().StartWith(identity.Value.ToString());
            return result;
        }
    }

    private sealed class ShortCircuitBehavior
        : IExecutionBehavior<ShortCircuitRequest, string>
    {
        public Task<string> ExecuteAsync(
            ExecutionContext<ShortCircuitRequest> context,
            ExecutionDelegate<string> next)
        {
            return Task.FromResult("short-circuited");
        }
    }
}
