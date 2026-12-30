using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Configuration;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Configuration.Services;

public sealed class ConfigurationStartupSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InspectStartup_WhenDeploymentChanges_ShouldPreserveFrozenProvenanceAndReadNestedSecrets(bool environmentFile)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"monica-startup-sources-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "deployment.json");
        try
        {
            await File.WriteAllTextAsync(path,
                """{"StartupSources":{"Name":"original","Credentials":{"main":{"Token":"dictionary-secret"}},"Items":[{"Token":"list-secret"}]}}""",
                TestContext.Current.CancellationToken);
            var builder = Host.CreateApplicationBuilder();
            using var configuration = builder.Configuration;
            configuration.Sources.Clear();
            if (environmentFile)
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Application:EnvironmentFiles:0"] = path });
                builder.SetMonicaEnvironmentFileInsertionIndex(0);
            }
            else configuration.AddJsonFile(path, optional: false, reloadOnChange: false);
            ConfigurationStartupOptionsReader reader = null!;
            builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                monica.GetStartupOptions<StartupSourceOptions>();
                reader = ConfigurationStartupOptionsReader.For(monica.Composition);
            });
            var definition = new ConfigurationDefinitionScanner().Scan(typeof(StartupSourceOptions));
            var context = new ConfigurationRuntimeContext { StartupOptions = reader };
            context.Capture(configuration);
            var registry = new ConfigurationDefinitionRegistry();
            registry.Publish([definition]);
            var inspector = new ConfigurationSourceInspector(context, registry,
                new ConfigurationPathProjector(), Options.Create(new ModuleConfigurationOption()));
            if (environmentFile)
            {
                var deploymentSource = inspector.GetSources().Single(source => source.PhysicalPath == path);
                deploymentSource.Kind.Should().Be(ConfigurationSourceKind.JsonFile);
                deploymentSource.IsWritable.Should().BeFalse();
                var file = await inspector.GetSourceFileViewAsync(deploymentSource.SourceKey, TestContext.Current.CancellationToken);
                file.Content.Should().Contain("original").And.Contain("dictionary-secret").And.Contain("list-secret");
                var originalFile = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
                (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Should().Be(originalFile);
            }
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StartupSources:Name"] = "Bearer",
                ["StartupSources:Credentials:main:Token"] = "changed-dictionary-secret"
            });

            var name = inspector.GetSourceChain(definition, LogicalPath.FromProperties("Name"));
            var credential = LogicalPath.FromProperties("Credentials").Append(new DictionaryKeySegment("main"))
                .Append(new PropertySegment("Token"));
            var item = LogicalPath.FromProperties("Items").Append(new ListIndexSegment(0)).Append(new PropertySegment("Token"));
            var chains = inspector.GetSourceChains(definition, [LogicalPath.Root, credential, item]);
            var disclosed = inspector.GetSourceChain(definition, credential);

            name.Kind.Should().Be(ConfigurationKind.Startup);
            name.StartupActualValue!.DisplayValue.Should().Be("original");
            name.StartupActualValue.StartupCandidate!.DisplayValue.Should().Be("Bearer");
            name.StartupActualValue.StartupCandidate.RequiresRestart.Should().BeTrue();
            var actualSource = name.StartupValues.Single(value => value.IsEffective).Source;
            actualSource.Kind.Should().Be(ConfigurationSourceKind.JsonFile);
            actualSource.PhysicalPath.Should().Be(path);
            actualSource.IsWritable.Should().BeFalse();
            actualSource.Optional.Should().BeFalse();
            chains[0].StartupActualValue!.IsSensitive.Should().BeFalse();
            chains[0].StartupActualValue!.SnapshotValue!.Json.Should().Contain("dictionary-secret");
            chains[1].StartupActualValue!.IsSensitive.Should().BeTrue();
            chains[2].StartupActualValue!.DisplayValue.Should().Be("list-secret");
            disclosed.StartupActualValue!.DisplayValue.Should().Be("dictionary-secret");
            disclosed.StartupActualValue.StartupCandidate!.DisplayValue.Should().Be("changed-dictionary-secret");
            var projected = ConfigurationReadProjection.Chain(name, registry);
            projected.StartupActualValue!.StartupCandidate!.DisplayValue.Should().Be("Bearer");
            projected.Values.Single(value => value.IsEffective).DisplayValue.Should().Be("Bearer");
            foreach (var chain in chains)
            {
                var hidden = ConfigurationReadProjection.Chain(chain, registry);
                hidden.StartupActualValue!.SnapshotValue.Should().BeNull();
                hidden.StartupActualValue.StartupCandidate!.DisplayValue.Should().BeNull();
                hidden.StartupValues.Concat(hidden.Values).Should().OnlyContain(value => value.DisplayValue == null);
            }
            reader.Get<StartupSourceOptions>().Name.Should().Be("original");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Configuration("StartupSources", Kind = ConfigurationKind.Startup)]
    public sealed class StartupSourceOptions
    {
        public string Name { get; set; } = "default";
        public Dictionary<string, Credential> Credentials { get; set; } = [];
        public List<Credential> Items { get; set; } = [];
    }

    public sealed class Credential
    {
        [OptionSetting(IsSensitive = true)] public string Token { get; set; } = string.Empty;
    }
}
