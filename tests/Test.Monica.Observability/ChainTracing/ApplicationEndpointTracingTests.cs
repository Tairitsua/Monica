using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.ChainTracing.Abstractions;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Execution.Http;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Services;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.ChainTracing;

public sealed class ApplicationEndpointTracingTests
{
    [Fact]
    public async Task Fail_WhenEndpointThrows_ShouldAttachCompletedChainAndExceptionToTheResponse()
    {
        await using var application = await new ChainTracingTestApplicationFactory(true).CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        var context = new DefaultHttpContext();
        var trace = services.GetRequiredService<IApplicationEndpointTracing>().Begin(context, "Test.Get", "Test.Get.get");
        trace.Fail(new InvalidOperationException("endpoint failure"));
        var response = Result.Failure("Safe failure", ResultStatus.InternalError);
        services.GetRequiredService<IExceptionResponseDiagnostics>().Attach(context, response);

        var root = services.GetRequiredService<IChainTracing>().GetCurrentChain()!.Root!;
        root.EndTime.Should().NotBeNull();
        root.ExceptionId.Should().NotBeNullOrEmpty();
        var metadata = JsonSerializer.SerializeToElement(response, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("metadata");
        metadata.GetProperty("chain").GetProperty("exceptionId").GetString().Should().Be(root.ExceptionId);
        metadata.GetProperty("diagnostics").GetProperty("exceptions").EnumerateArray()
            .Should().ContainSingle(entry => entry.GetProperty("id").GetString() == root.ExceptionId
                && entry.GetProperty("message").GetString() == "endpoint failure");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_WhenEndpointReturnsAnEnvelope_ShouldAttachChainOnlyForDiagnosticHosts(bool exposeDiagnostics)
    {
        await using var application = await new ChainTracingTestApplicationFactory(exposeDiagnostics).CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        var context = new DefaultHttpContext { RequestServices = services };
        var endpoint = services.GetService<IApplicationEndpointTracing>();
        (endpoint is not null).Should().Be(exposeDiagnostics);
        var trace = endpoint?.Begin(context, "Test.Get", "Test.Get.get");
        if (services.GetService<IChainTracing>() is { } tracing)
        {
            var database = tracing.BeginTrace("SELECT 1", null);
            tracing.EndTrace(database);
        }
        var response = Result.Failure("Safe failure");
        trace?.Complete(response);
        ResultHttpProjection.Prepare(response, context);

        var metadata = JsonSerializer.SerializeToElement(response, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("metadata");
        metadata.GetProperty("traceId").GetString().Should().Be(ResultTraceId.Capture(context));
        metadata.GetProperty("error").GetProperty("traceId").GetString().Should().Be(ResultTraceId.Capture(context));
        metadata.TryGetProperty("chain", out var chain).Should().Be(exposeDiagnostics);
        if (exposeDiagnostics) chain.ToString().Should().Contain("SELECT 1");
    }

    [Fact]
    public async Task Complete_WhenStatusIsInvalid_ShouldRecordFailedAttemptAndEndpointWithoutThrowing()
    {
        await using var application = await new ChainTracingTestApplicationFactory(true).CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        var endpoint = services.GetRequiredService<IApplicationEndpointTracing>()
            .Begin(new DefaultHttpContext(), "Test.Get", "Test.Get.get");
        var attempt = services.GetRequiredService<IRemoteCallTracing>().Begin("Child.Get", "Child");
        var response = new Result();

        attempt!.Complete(response);
        endpoint.Complete(response);

        var root = services.GetRequiredService<IChainTracing>().GetCurrentChain()!.Root!;
        root.IsFailed.Should().BeTrue();
        root.Children.Should().ContainSingle().Which.IsFailed.Should().BeTrue();
        response.Status.Should().Be(ResultStatus.Unknown);
    }

    private sealed class ChainTracingTestApplicationFactory(bool exposeDiagnostics)
        : MonicaTestApplicationFactory<ModuleChainTracing>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.DebugMode = exposeDiagnostics);
            builder.AddChainTracing().UseEndpointTracing().UseExecutionTracing();
        }
    }
}
