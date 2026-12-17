using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Application.Abstractions;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.DependencyInjection.Facades;
using Monica.Core.DependencyInjection.Models;
using Monica.Core.Diagnostics;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.DependencyInjection.Activation;

public sealed class DependencyInjectionModuleTests
{
    [Fact]
    public async Task Inspect_WhenDescriptorsOverlap_ShouldPreserveOrderAndKeyIdentityWithoutActivatingFactories()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddTransient<IStore, FirstStore>();
        builder.Services.AddKeyedSingleton<IStore>(42, new FirstStore());
        builder.Services.AddKeyedTransient<IStore>("42", (_, _) => throw new InvalidOperationException());
        builder.AddMonicaWithTestDiscovery(typeof(DependencyInjectionModuleTests).Assembly, _ => false, monica =>
        {
            monica.AddAuthorization(auth => auth.For(DependencyInjectionPermissions.View).AllowAnonymous());
            monica.AddDependencyInjection();
        });
        builder.Services.AddScoped<IStore, LastStore>();
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider;
        var facade = provider.GetRequiredService<DependencyInjectionDiagnosticsFacade>();
        var snapshot = (await facade.GetSnapshotAsync()).Data!;
        var entries = snapshot.Descriptors.Where(item => item.ServiceType == typeof(IStore).GetCleanFullName()).ToArray();

        Assert.Equal(4, entries.Length);
        Assert.Equal(snapshot.Descriptors.Count, snapshot.TotalDescriptorCount);
        Assert.Equal(entries[0].Index, entries[3].ServiceIdentityIndex);
        Assert.Equal(3, entries.Select(item => item.ServiceIdentityIndex).Distinct().Count());
        Assert.Equal(ServiceLifetime.Transient, entries[0].Lifetime);
        Assert.Equal(ServiceLifetime.Scoped, entries[3].Lifetime);
        Assert.Equal(DependencyInjectionDescriptorImplementationKind.Type, entries[3].ImplementationKind);
        Assert.Equal(typeof(LastStore).GetCleanFullName(), entries[3].ImplementationType);
        Assert.Equal(DependencyInjectionDescriptorImplementationKind.Instance, entries[1].ImplementationKind);
        Assert.Equal(DependencyInjectionDescriptorImplementationKind.Factory, entries[2].ImplementationKind);
        Assert.Equal("42", entries[1].ServiceKey);
        Assert.Equal("42", entries[2].ServiceKey);
        Assert.NotNull(entries[2].FactoryDisplay);
        Assert.Same(snapshot, (await facade.GetSnapshotAsync()).Data);
        Assert.IsType<LastStore>(provider.GetRequiredService<IStore>());
        Assert.Equal(2, provider.GetServices<IStore>().Count());
    }

    [Fact]
    public void Resolve_WhenOnlyCacheIsEnabled_ShouldCachePerScopeAndLeaveBusinessRegistrationToModules()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddTransient<FirstStore>();
        builder.AddMonicaWithTestDiscovery(typeof(PriceService).Assembly, type => type == typeof(PriceService), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault().Add(typeof(PriceService).Assembly));
            monica.AddDependencyInjection();
        });
        using var host = builder.Build();
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();
        var cache = first.ServiceProvider.GetRequiredService<ICachedServiceProvider>();
        var store = cache.GetRequiredService<FirstStore>();
        Assert.Same(first.ServiceProvider, cache.UnderlyingProvider);
        Assert.Same(store, cache.GetRequiredService<FirstStore>());
        Assert.NotSame(store, second.ServiceProvider.GetRequiredService<ICachedServiceProvider>().GetRequiredService<FirstStore>());
        Assert.Null(first.ServiceProvider.GetService<PriceService>());
    }

    [Fact]
    public void Application_WhenDomainServiceIsDiscovered_ShouldExposeTransientSelfAndContract()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(PriceService).Assembly, type => type == typeof(PriceService), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault().Add(typeof(PriceService).Assembly));
            monica.AddApplication();
        });
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider;
        Assert.IsType<PriceService>(provider.GetRequiredService<IPricing>());
        Assert.NotSame(provider.GetRequiredService<IPricing>(), provider.GetRequiredService<IPricing>());
        Assert.NotSame(provider.GetRequiredService<PriceService>(), provider.GetRequiredService<PriceService>());
    }

    private interface IStore;
    private sealed class FirstStore : IStore;
    private sealed class LastStore : IStore;
    private interface IPricing { decimal Price { get; } }
    private sealed class PriceService : DomainService, IPricing
    {
        public decimal Price => 1;
    }
}
