using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.Modules;

/// <summary>Registers the host-owned network transport services.</summary>
public static class DataChannelNetworkRegistration
{
    /// <summary>Installs the shared TCP connection registry for this host. UDP requires no registry.</summary>
    public static ModuleRegistration<ModuleDataChannel, ModuleDataChannelOption> UseNetworkTransport(
        this ModuleRegistration<ModuleDataChannel, ModuleDataChannelOption> registration)
        => registration.ConfigureServices(context => context.Services.TryAddSingleton<TcpConnectionRuntime>());
}
