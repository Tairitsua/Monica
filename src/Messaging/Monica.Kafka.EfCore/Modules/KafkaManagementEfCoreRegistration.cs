using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.EventBus.Kafka.Abstractions;
using Monica.Kafka.EfCore.Providers.EfCore;

namespace Monica.Modules;

public static class KafkaManagementEfCoreRegistration
{
    /// <summary>
    /// Uses an EF Core repository for Kafka console clusters and performance snapshots.
    /// </summary>
    /// <param name="module">The Kafka EventBus registration to configure.</param>
    /// <param name="optionsAction">Configures the EF Core provider and options for the Kafka console DbContext.</param>
    /// <returns>The current registration.</returns>
    public static ModuleRegistration<ModuleKafkaManagement, ModuleKafkaManagementOption> UseEfCoreStore(this ModuleRegistration<ModuleKafkaManagement, ModuleKafkaManagementOption> module, Action<IServiceProvider, DbContextOptionsBuilder> optionsAction)
    {
        ArgumentNullException.ThrowIfNull(optionsAction);

        module.Require<ModuleRepository, ModuleRepositoryOption>(repository =>
            repository.AddRepositoryDbContext<KafkaConsoleDbContext>(optionsAction, DbContextProviderType.Default));

        module.ConfigureServices(context =>
        {
            context.Services.RemoveAll<IKafkaConsoleRepository>();
            context.Services.AddScoped<IKafkaConsoleRepository, EfCoreKafkaConsoleRepository>();
        }, ModuleRegistrationOrder.Late);
        return module;
    }

}
