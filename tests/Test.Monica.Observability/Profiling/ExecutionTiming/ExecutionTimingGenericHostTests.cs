using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Execution;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Profiling.ExecutionTiming.Abstractions;
using Monica.Profiling.ExecutionTiming.Models;
using Xunit;

namespace Test.Monica.Profiling.ExecutionTiming;

public sealed class ExecutionTimingGenericHostTests
{
    [Theory]
    [InlineData(ExecutionTimingAggregationMode.Inline)]
    [InlineData(ExecutionTimingAggregationMode.BackgroundBatch)]
    public async Task StartAsync_WhenUsingGenericHost_ShouldRetainNonWebTimingCapabilities(
        ExecutionTimingAggregationMode aggregationMode)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            var timing = monica.AddExecutionTiming();
            _ = aggregationMode switch
            {
                ExecutionTimingAggregationMode.Inline => timing.UseInlineAggregation(),
                ExecutionTimingAggregationMode.BackgroundBatch =>
                    timing.UseBackgroundBatchAggregation(TimeSpan.FromMilliseconds(10)),
                _ => throw new ArgumentOutOfRangeException(nameof(aggregationMode), aggregationMode, null)
            };
        });

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        var factory = host.Services.GetRequiredService<IExecutionTimingFactory>();
        var query = host.Services.GetRequiredService<IExecutionTimingQuery>();
        var application = host.Services.GetRequiredService<MonicaApplication>();

        using (factory.BeginScope("test.generic-host", "Generic Host timing"))
        {
        }

        query.GetStatistics("test.generic-host").Should().Match<ExecutionTimingStatistics>(statistics =>
            statistics.ExecutionCount == 1 && statistics.DisplayName == "test.generic-host" && statistics.ExecutionPoint == null);

        const string operationId = "Catalog.IContractCatalog.ReadAsync";
        var invocationId = Guid.NewGuid();
        var executionPoint = ApplicationExecutionPoints.Operation.Value;
        using (factory.BeginInvocation(operationId, "Read catalog", invocationId, executionPoint: executionPoint))
        {
            var running = query.GetRunningOperations()[invocationId];
            running.OperationKey.Should().Be(operationId);
            running.ExecutionPoint.Should().Be(executionPoint);
        }

        query.GetStatistics(operationId).Should().Match<ExecutionTimingStatistics>(statistics =>
            statistics.OperationKey == operationId && statistics.ExecutionPoint == executionPoint);
        application.Modules.RuntimeSnapshots.Should().ContainSingle(snapshot =>
            snapshot.ModuleType == typeof(ModuleExecutionTiming)
            && snapshot.IsWebModule
            && !snapshot.RequiresWebHost);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MapMonica_WhenUsingWebHost_ShouldUseTheSharedMinimalApiSwitch(bool enableMinimalApi)
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(monica => monica.AddExecutionTiming(options =>
            options.EnableMinimalApi = enableMinimalApi));

        await using var application = builder.Build();
        application.UseMonica();
        application.MapMonica();

        var routes = ((IEndpointRouteBuilder)application).DataSources
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(static endpoint => endpoint.RoutePattern.RawText)
            .ToArray();

        if (enableMinimalApi)
        {
            routes.Should().Contain("/execution-timing/statistics");
            routes.Should().Contain("/execution-timing/running");
        }
        else
        {
            routes.Should().NotContain("/execution-timing/statistics");
            routes.Should().NotContain("/execution-timing/running");
        }
    }
}
