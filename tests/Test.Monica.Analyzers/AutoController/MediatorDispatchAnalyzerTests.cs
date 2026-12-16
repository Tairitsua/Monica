using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Monica.Generators.AutoController;
using Monica.Generators.AutoController.Diagnostics;
using Xunit;

namespace Test.Monica.Generators.AutoController;

public sealed class MediatorDispatchAnalyzerTests
{
    [Fact]
    public async Task Analyze_WhenSharedHelperErasesRequestOwner_ShouldRejectForwarding()
    {
        var run = GeneratorTestHarness.Run("""
            using Monica.Core.Mediator;
            using System.Threading.Tasks;
            public static class Forwarder
            {
                public static Task<T> Forward<T>(IMediator mediator, IRequest<T> request) => mediator.Send(request);
            }
            """);
        Assert.Empty(run.OutputErrors);
        var diagnostics = await run.OutputCompilation.WithAnalyzers([new RequestHandlerDependencyAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("AC1030", diagnostic.Id));
    }

    [Fact]
    public async Task Analyze_WhenInjectingOrResolvingMediator_ShouldRejectUnusedDependenciesToo()
    {
        var run = GeneratorTestHarness.Run("""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using Monica.Core.DependencyInjection.Services;
            using Monica.Core.Mediator;
            public sealed class Consumer(IMediator first, IEnumerable<Mediator> concrete)
            {
                [Inject] public IMediator Dispatcher { get; set; } = null!;
                public void Action([FromServices] IMediator service, IServiceProvider services, CachedServiceProvider cache)
                {
                    _ = services.GetRequiredKeyedService<IMediator>("primary");
                    _ = services.GetService(typeof(Mediator));
                    _ = cache.GetService(typeof(IMediator));
                    _ = services.GetServices<IMediator>();
                    Action<IMediator> endpoint = (IMediator inferred) => { };
                    _ = ActivatorUtilities.GetServiceOrCreateInstance(services, typeof(IMediator));
                }
            }
            """);
        Assert.Empty(run.OutputErrors);
        var diagnostics = await run.OutputCompilation.WithAnalyzers([new RequestHandlerDependencyAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.All(diagnostics, diagnostic => Assert.Equal("AC1030", diagnostic.Id));
        var sites = diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)
            .Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Equal(["first", "concrete", "Dispatcher", "service", """services.GetRequiredKeyedService<IMediator>("primary")""",
            "services.GetService(typeof(Mediator))", "cache.GetService(typeof(IMediator))", "services.GetServices<IMediator>()", "inferred",
            "ActivatorUtilities.GetServiceOrCreateInstance(services, typeof(IMediator))"], sites);
    }

    [Theory]
    [InlineData("ApplicationDomain(DomainId.Shipping)")]
    [InlineData("""ApplicationRole("Shipping.Intake", "Shipping")""")]
    public async Task Analyze_WhenDispatchingRequests_ShouldRequireGeneratedApisForAllBusinessRequests(string ownership)
    {
        var foreignContracts = GeneratorTestHarness.CompileToMetadataReference("Protocol", """
            using Monica.ApplicationModel.Abstractions;
            namespace Example.PublishedLanguages.DomainOrdering.Requests;
            public sealed record CommandAccept : ICommand;
            public sealed record QueryReceipt : IQuery<int>;
            """, TestContext.Current.CancellationToken);
        var foreignCore = GeneratorTestHarness.CompileToMetadataReference("OrderCore", """
            using Monica.ApplicationModel.Abstractions;
            using Monica.ApplicationModel.Annotations;
            [assembly: ApplicationDomain("Ordering")]
            namespace Orders;
            public sealed record CheckOrder : ICommand;
            """, TestContext.Current.CancellationToken);
        var run = GeneratorTestHarness.RunWithReferences($$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Monica.ApplicationModel.Abstractions;
            using Monica.ApplicationModel.Annotations;
            using Monica.Core.Mediator;
            using Monica.Core.Results;
            using Example.PublishedLanguages.DomainOrdering.Requests;
            using Example.PublishedLanguages.DomainShipping.Contracts;
            using Example.PublishedLanguages.DomainShipping.Requests;
            [assembly: {{ownership}}]
            enum DomainId { Shipping }

            namespace Example.PublishedLanguages.DomainShipping.Requests
            {
                /// <summary>Ships one order.</summary>
                [HttpEndpoint(ApiHttpMethod.Post, "ship")]
                public sealed record CommandShip : ICommand;
                public sealed record QueryPrivate : IQuery<int>;
            }
            sealed record LocalCheck : ICommand;
            sealed class Carrier { public void Send(CommandAccept request) { } }

            sealed class Consumer
            {
                void Call(IServiceProvider services, IMediator mediator, Mediator concrete, IShippingCommandApi api,
                    QueryReceipt query, IRequest<Result> erased, CancellationToken token)
                {
                    _ = services.GetRequiredService<IMediator>().Send(new CommandAccept(), token);
                    _ = concrete.Send(cancellationToken: token, request: query);
                    _ = mediator.Send(new Orders.CheckOrder());
                    _ = mediator.Send(new CommandShip());
                    _ = mediator.Send(erased);
                    Func<IRequest<Result>, CancellationToken, Task<Result>> dispatch = mediator.Send<Result>;
                    _ = mediator.Send(new QueryPrivate());
                    _ = mediator.Send(new LocalCheck());
                    _ = api.Ship(new CommandShip(), token);
                    new Carrier().Send(new CommandAccept());
                }
            }
            """, [foreignContracts, foreignCore], new ApiClientSourceGenerator());

        Assert.Empty(run.OutputErrors);
        var diagnostics = await run.OutputCompilation.WithAnalyzers([new RequestHandlerDependencyAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("AC1030", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        });
        var sites = diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)
            .ThenByDescending(diagnostic => diagnostic.Location.SourceSpan.Length)
            .Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Equal([
            "mediator", "services.GetRequiredService<IMediator>().Send(new CommandAccept(), token)",
            "services.GetRequiredService<IMediator>()",
            "concrete.Send(cancellationToken: token, request: query)",
            "mediator.Send(new Orders.CheckOrder())", "mediator.Send(new CommandShip())",
            "mediator.Send(erased)", "mediator.Send<Result>", "mediator.Send(new QueryPrivate())", "mediator.Send(new LocalCheck())"
        ], sites);
    }
}
