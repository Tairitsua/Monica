using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Polly.Registry;
using Xunit;

namespace Test.Monica.Hosting.ServiceDiscovery.Services;

public sealed class HeartbeatRetryTests
{
    [Fact]
    public async Task AddServiceDiscovery_WhenHeartbeatFailsTransiently_ShouldRetryWithoutHostConfiguration()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddServiceDiscovery().AsStandalone().UseMemoryStorage();
        });

        using var host = builder.Build();
        var heartbeat = host.Services.GetRequiredService<ResiliencePipelineProvider<string>>()
            .GetPipeline(ModuleServiceDiscovery.ResiliencePipelineName);
        var attempts = 0;
        await heartbeat.ExecuteAsync(_ =>
        {
            if (++attempts == 1) throw new IOException("Transient store failure");
            return ValueTask.CompletedTask;
        }, TestContext.Current.CancellationToken);

        Assert.Equal(2, attempts);
    }
}
