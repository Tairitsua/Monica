using Monica.Testing.Hosting;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Bootstrap;
using Monica.Core.Configuration;
using Monica.Configuration.Models;
using Monica.Core;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.BuildingBlocks.Abstractions;
using Xunit;

namespace Test.Monica.BuildingBlocks;

public sealed class BuildingBlocksGenericHostTests
{
    [Fact]
    public void Build_WhenUsingGenericHost_ShouldRetainBuildingBlockDiscoveryServices()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(BuildingBlocksGenericHostTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.BuildingBlocks"), monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddBuildingBlocks();
        });

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();

        host.Services.GetRequiredService<IBuildingBlockCatalog>().Should().NotBeNull();
        application.Modules.IsRegistered(typeof(ModuleModelQueryStatusEndpoint)).Should().BeFalse();
        application.Modules.IsRegistered(typeof(ModuleRepository)).Should().BeFalse();
        application.Modules.IsRegistered(typeof(ModuleApplicationEndpoints)).Should().BeFalse();
        application.Modules.RuntimeSnapshots.Should().ContainSingle(snapshot =>
            snapshot.ModuleType == typeof(ModuleBuildingBlocks)
            && snapshot.IsWebModule
            && !snapshot.RequiresWebHost);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Composition_KeepsTheSameConfigurationContractAndReload(bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("monica-configuration-");
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.AddMonicaWithTestDiscovery(typeof(BuildingBlocksGenericHostTests).Assembly,
                type => type == typeof(BuildingBlockCatalogTests.ReloadableOptions)
                    || type == typeof(BuildingBlockCatalogTests.ReloadableOptionsConsumer), monica =>
                {
                    monica.ConfigureTypeDiscovery(options => options.ExcludeDefault().Add(typeof(BuildingBlockCatalogTests).Assembly));
                    monica.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
                    monica.AddConfiguration(MonicaConfigurationInputPlan.Create(inputs =>
                        inputs.UseFileConfigurationStore(options => options.RootDirectory = directory.FullName)));
                    if (enabled) monica.AddBuildingBlocks();
                });

            using var host = builder.Build();
            var registry = host.Services.GetRequiredService<IConfigurationDefinitionRegistry>();
            var definition = registry.GetRequired("Test.ReloadableOptions");
            if (enabled)
            {
                var catalog = host.Services.GetRequiredService<IBuildingBlockCatalog>();
                Assert.NotNull(catalog.FindByFullName(typeof(BuildingBlockCatalogTests.ReloadableOptionsConsumer).FullName));
                Assert.Same(definition, registry.GetRequired(definition.DefinitionKey));
            }
            Assert.Equal(ConfigurationReloadBehavior.Unknown, definition.ReloadBehavior);

            await host.StartAsync(TestContext.Current.CancellationToken);
            await using var scope = host.Services.CreateAsyncScope();
            var monitor = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<BuildingBlockCatalogTests.ReloadableOptions>>();
            Assert.Equal(0, monitor.CurrentValue.Limit);
            var editor = scope.ServiceProvider.GetRequiredService<IOptionsEditor<BuildingBlockCatalogTests.ReloadableOptions>>();
            var saved = await editor.UpdateAsync(edit => edit.Set(x => x.Limit, 42),
                "Verify configuration ownership", TestContext.Current.CancellationToken);
            Assert.Equal(OptionsWriteStatus.Applied, saved.Status);
            Assert.Equal(ConfigurationChangeImpact.NeedsReview, saved.Impact);
            Assert.Empty(saved.Warnings);
            Assert.Equal(42, monitor.CurrentValue.Limit);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Resolve_Concurrently_ShouldPublishOneFullyConnectedCatalog()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonicaWithTestDiscovery(typeof(BuildingBlocksGenericHostTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.BuildingBlocks"), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options
                .ExcludeDefault()
                .Add(typeof(BuildingBlockCatalogTests).Assembly));
            monica.AddBuildingBlocks();
        });

        using var host = builder.Build();
        var resolutions = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(
                () => host.Services.GetRequiredService<IBuildingBlockCatalog>(),
                TestContext.Current.CancellationToken))
            .ToArray();
        var catalogs = await Task.WhenAll(resolutions);

        catalogs.Should().OnlyContain(catalog => ReferenceEquals(catalog, catalogs[0]));
        catalogs[0]
            .FindByFullName(typeof(BuildingBlockCatalogTests.CompleteDomainService).FullName)!
            .Dependencies.Should().ContainSingle(dependency =>
                dependency.ClrType == typeof(BuildingBlockCatalogTests.DependencyDomainService));
    }
}
