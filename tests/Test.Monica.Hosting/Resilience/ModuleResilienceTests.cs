using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Polly;
using Polly.Registry;
using Polly.Retry;
using Xunit;

namespace Test.Monica.Hosting.Resilience;

public sealed class ModuleResilienceTests
{
    [Fact]
    public void AddResilience_WithNoConfiguredPipelines_ShouldRegisterProviderAndRegistry()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddResilience();
        });

        using var host = builder.Build();
        var provider = host.Services.GetRequiredService<ResiliencePipelineProvider<string>>();
        var registry = host.Services.GetRequiredService<ResiliencePipelineRegistry<string>>();

        provider.Should().NotBeNull();
        registry.Should().NotBeNull();
    }

    [Fact]
    public async Task ConfigureDefaultPipeline_ShouldResolveAndExecuteRetries()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddResilience()
                .ConfigureDefaultPipeline(pipeline => pipeline.AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    Delay = TimeSpan.Zero
                }));
        });

        using var host = builder.Build();
        var provider = host.Services.GetRequiredService<ResiliencePipelineProvider<string>>();
        var pipeline = provider.GetPipeline(ResiliencePipelineNames.Default);

        var attempts = 0;
        var result = await pipeline.ExecuteAsync(token =>
        {
            attempts++;
            if (attempts < 3)
            {
                throw new InvalidOperationException("Transient failure");
            }

            return ValueTask.FromResult("ok");
        }, TestContext.Current.CancellationToken);

        attempts.Should().Be(3);
        result.Should().Be("ok");
    }

    [Fact]
    public async Task AddResiliencePipeline_WhenReconfiguredAcrossOverloads_ShouldReplacePreviousDefinition()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(new RetryProbeConfiguration(MaxRetries: 1));
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddResilience()
                .AddResiliencePipeline("override-test", pipeline => pipeline.AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = 4,
                    Delay = TimeSpan.Zero
                }))
                .AddResiliencePipeline("override-test", (pipeline, context) =>
                {
                    var probe = context.ServiceProvider.GetRequiredService<RetryProbeConfiguration>();
                    pipeline.AddRetry(new RetryStrategyOptions
                    {
                        MaxRetryAttempts = probe.MaxRetries,
                        Delay = TimeSpan.Zero
                    });
                });
        });

        using var host = builder.Build();
        var pipeline = host.Services
            .GetRequiredService<ResiliencePipelineProvider<string>>()
            .GetPipeline("override-test");

        var attempts = 0;
        var act = async () => await pipeline.ExecuteAsync(_ =>
        {
            attempts++;
            throw new InvalidOperationException("Always fails");
        }, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>();
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task AddResiliencePipeline_GenericAndUntypedWithSameName_ShouldCoexistIndependently()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddResilience()
                .AddResiliencePipeline("shared-key", pipeline => pipeline.AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = 1,
                    Delay = TimeSpan.Zero
                }))
                .AddResiliencePipeline<string>("shared-key", pipeline => pipeline.AddRetry(new RetryStrategyOptions<string>
                {
                    MaxRetryAttempts = 2,
                    Delay = TimeSpan.Zero,
                    ShouldHandle = new PredicateBuilder<string>().HandleResult(static value => value == "retry")
                }));
        });

        using var host = builder.Build();
        var provider = host.Services.GetRequiredService<ResiliencePipelineProvider<string>>();

        var typedAttempts = 0;
        var typedValue = await provider.GetPipeline<string>("shared-key").ExecuteAsync(_ =>
        {
            typedAttempts++;
            return ValueTask.FromResult(typedAttempts < 3 ? "retry" : "done");
        }, TestContext.Current.CancellationToken);

        var untypedAttempts = 0;
        await provider.GetPipeline("shared-key").ExecuteAsync(_ =>
        {
            untypedAttempts++;
            if (untypedAttempts < 2)
            {
                throw new InvalidOperationException("Retry once");
            }

            return ValueTask.CompletedTask;
        }, TestContext.Current.CancellationToken);

        typedAttempts.Should().Be(3);
        typedValue.Should().Be("done");
        untypedAttempts.Should().Be(2);
    }

    [Fact]
    public void ConfigurePipeline_WithInvalidArguments_ShouldThrow()
    {
        var option = new ModuleResilienceOption();

        var blankName = () => option.ConfigurePipeline("   ", static _ => { });
        var nullDelegate = () => option.ConfigurePipeline("valid", (Action<ResiliencePipelineBuilder>)null!);
        var blankTypedName = () => option.ConfigurePipeline<string>("", static _ => { });
        var nullTypedDelegate = () => option.ConfigurePipeline<string>("valid", (Action<ResiliencePipelineBuilder<string>>)null!);

        blankName.Should().Throw<ArgumentException>();
        nullDelegate.Should().Throw<ArgumentNullException>();
        blankTypedName.Should().Throw<ArgumentException>();
        nullTypedDelegate.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task AddServiceDiscovery_ShouldRegisterHeartbeatPipeline_AndAllowHostOverride()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddServiceDiscovery()
                .AsStandalone()
                .UseMemoryStorage();
            monica.AddResilience()
                .AddResiliencePipeline(ModuleServiceDiscovery.ResiliencePipelineName, pipeline => pipeline.AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = 1,
                    Delay = TimeSpan.Zero
                }));
        });

        using var host = builder.Build();
        var pipeline = host.Services
            .GetRequiredService<ResiliencePipelineProvider<string>>()
            .GetPipeline(ModuleServiceDiscovery.ResiliencePipelineName);

        var attempts = 0;
        var act = async () => await pipeline.ExecuteAsync(_ =>
        {
            attempts++;
            throw new InvalidOperationException("Heartbeat failure");
        }, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>();
        attempts.Should().Be(2);
    }

    private sealed record RetryProbeConfiguration(int MaxRetries);
}
