using Microsoft.Extensions.DependencyInjection;
using Monica.EventBus.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.EventBus.UI.State;
using Monica.Modules;
using Monica.Testing.Hosting;

namespace Test.Monica.UI.EventBus.State.Support;

internal sealed class EventBusWorkbenchScenarioFactory : MonicaTestApplicationFactory<EventBusWorkbenchState>
{
    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthorization(auth => auth.ForGroup(EventBusPermissions.Group).AllowAnonymous());
        builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
        builder.AddEventBus(options => options.DisableAutoDiscovery = true)
            .UseInProcess()
            .UseInProcess("default")
            .UseInProcess("orders")
            .UseInProcess("Orders");
        builder.AddEventBus().ConfigureServices(context => context.Services.AddSingleton(
            new EventTransportRegistration("external", EventTransportLocality.CrossHost)));
        builder.AddEventBusUI();
    }
}
