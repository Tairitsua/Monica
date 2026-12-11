using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class MonicaConfigurationProviderActivationHostedService(
    IServiceProvider services, IConfigurationDefinitionRegistry definitions) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (MonicaConfigurationProviderActivationCoordinator.ShouldActivate(definitions, services))
            await services.GetRequiredService<MonicaConfigurationProviderActivationCoordinator>().ActivateAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
