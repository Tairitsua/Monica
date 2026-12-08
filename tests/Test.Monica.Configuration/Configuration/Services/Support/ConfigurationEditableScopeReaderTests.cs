using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Projection;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Core.Configuration;
using Monica.Modules;
using NSubstitute;
using Xunit;

namespace Test.Monica.Configuration.Services.Support;

public sealed class ConfigurationEditableScopeReaderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("editable-scope-").FullName;
    private readonly ConfigurationManager _configuration = new();
    private readonly ConfigurationJsonFileSourceWriter _writer = new();
    private readonly ConfigurationDefinition _definition = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher())
        .Scan(typeof(EditableOptions));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenScope_PairsLoadedSecretWithFileRevisionAcrossRotationAndReload(bool plainJson)
    {
        const string oldJson = """{"Edit":{"Providers":[{"Url":"one","Token":"old"}]}}""";
        const string newJson = """{"Edit":{"Providers":[{"Url":"one","Token":"rotated"}]}}""";
        var file = await AddFileAsync("providers.json", oldJson, true, plainJson);
        var reader = Reader();
        var path = LogicalPath.FromProperties("Providers");
        var ct = TestContext.Current.CancellationToken;
        var before = await reader.ReadAsync(_definition, path, null, ct);
        var owner = before.GetWriteSources(path).Should().ContainSingle().Which;
        var previous = before.FileSources[owner.SourceKey];
        previous.Values["Edit"]!.Json.Should().Contain("old");

        await File.WriteAllTextAsync(file, newJson, ct);
        var stale = () => reader.ReadAsync(_definition, path, null, ct);
        await stale.Should().ThrowAsync<ConfigurationConcurrencyConflictException>();
        ((IConfigurationRoot)_configuration).Reload();
        var after = await reader.ReadAsync(_definition, path, null, ct);
        after.Scope.Value.SnapshotValue!.Json.Should().Contain("rotated");
        after.FileSources[owner.SourceKey].Revision.Should().NotBe(previous.Revision);
        var staleWrite = () => _writer.WriteAsync(owner, "Edit:Providers", ConfigurationMutationKind.Set,
            ConfigurationStoredValue.FromJson("""[{"Url":"two","Token":"old"}]"""), previous.Revision, ct);
        await staleWrite.Should().ThrowAsync<ConfigurationConcurrencyConflictException>();
        (await File.ReadAllTextAsync(file, ct)).Should().Be(newJson);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefinitionScope_UsesActualEmptyContainerOwnerAndKeepsNullDistinctFromMissing(bool writable)
    {
        await AddFileAsync("providers.json", """{"Edit":{"Providers":[],"Map":null,"OptionalProviders":null}}""", writable);
        await AddFileAsync("other.json", """{"Edit":{"Label":"other"}}""", true);
        var view = await Reader().ReadAsync(_definition, LogicalPath.Root, null, TestContext.Current.CancellationToken);
        view.GetWriteSources(LogicalPath.Root).Should().HaveCount(2);
        var providers = LogicalPath.FromProperties("Providers");
        var first = providers.Append(new ListItemKeySegment("new")).Append(new PropertySegment("Token"));
        foreach (var path in new[] { providers, first })
        {
            var source = view.GetWriteSources(path).Should().ContainSingle().Which;
            source.DisplayName.Should().Be("providers.json");
            source.IsWritable.Should().Be(writable);
        }
        view.Values.Single(entry => entry.Value.LogicalPath == LogicalPath.FromProperties("OptionalProviders"))
            .Value.SnapshotValue!.Json.Should().Be("null");
        var map = view.Values.Single(entry => entry.Value.LogicalPath == LogicalPath.FromProperties("Map"));
        map.Value.SnapshotValue!.Json.Should().Be("null");
        map.Value.DisplayValue.Should().BeNull();
        view.Values.Single(entry => entry.Value.LogicalPath == LogicalPath.FromProperties("Absent")).Value.SnapshotValue.Should().BeNull();
        view.GetWriteSources(LogicalPath.FromProperties("Label")).Single().DisplayName.Should().Be("other.json");
    }

    [Fact]
    public async Task OverrideRemovedDuringRead_RetriesAndReturnsMatchingValueOwnerAndRevision()
    {
        var ct = TestContext.Current.CancellationToken;
        await AddFileAsync("lower.json", """{"Edit":{"Label":"lower"}}""", true);
        var upper = await AddFileAsync("upper.json", """{"Edit":{"Label":"upper"}}""", false);
        var writer = Substitute.For<IConfigurationJsonFileSourceWriter>();
        writer.ReadPhysicalValuesAsync(Arg.Any<ConfigurationSourceDescriptor>(), Arg.Any<IReadOnlyList<string>>(), ct)
            .Returns(call => _writer.ReadPhysicalValuesAsync(call.Arg<ConfigurationSourceDescriptor>(),
                call.Arg<IReadOnlyList<string>>(), ct));
        var removed = false;
        writer.GetRevisionAsync(Arg.Any<ConfigurationSourceDescriptor>(), ct).Returns(async call =>
        {
            var source = call.Arg<ConfigurationSourceDescriptor>();
            if (!removed && source.PhysicalPath == upper)
            {
                removed = true;
                await File.WriteAllTextAsync(upper, "{}", ct);
                ((IConfigurationRoot)_configuration).Reload();
            }
            return await _writer.GetRevisionAsync(source, ct);
        });
        var path = LogicalPath.FromProperties("Label");
        var view = await Reader(writer).ReadAsync(_definition, path, null, ct);
        removed.Should().BeTrue();
        view.Scope.Value.DisplayValue.Should().Be("lower");
        var source = view.GetWriteSources(path).Should().ContainSingle().Which;
        source.DisplayName.Should().Be("lower.json");
        view.FileSources[source.SourceKey].Revision.Should().Be(await _writer.GetRevisionAsync(source, ct));
    }

    private async Task<string> AddFileAsync(string name, string json, bool writable, bool plainJson = false)
    {
        var path = Path.Combine(_directory, name);
        await File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);
        if (plainJson) _configuration.AddJsonFile(path, false, false);
        else _configuration.AddShapeAwareJsonFile(path, false, false);
        ManagedJsonConfigurationSourceRegistry.Add(_configuration,
            new ManagedJsonConfigurationSourceRegistration { Path = path, DisplayName = name, IsWritable = writable });
        return path;
    }

    private ConfigurationEditableScopeReader Reader(IConfigurationJsonFileSourceWriter? writer = null)
    {
        var context = new ConfigurationRuntimeContext();
        context.Capture(_configuration);
        var registry = new ConfigurationDefinitionRegistry();
        registry.Register(_definition);
        var inspector = new ConfigurationSourceInspector(context, registry, new ConfigurationPathProjector(),
            Options.Create(new ModuleConfigurationOption()));
        return new(context, inspector, Substitute.For<IConfigurationEffectiveValueStore>(), writer ?? _writer,
            new ConfigurationObjectMaterializer(ConfigurationValidationTestServices.CreateLocalRegistry(typeof(EditableOptions))),
            new MonicaConfigurationProviderAccessor(), new ConfigurationRuntimeSnapshotLock());
    }

    public void Dispose()
    {
        _configuration.Dispose();
        Directory.Delete(_directory, true);
    }

    [Configuration("Edit")]
    private sealed class EditableOptions
    {
        public List<Provider>? Providers { get; set; }
        public List<Provider>? OptionalProviders { get; set; }
        public Dictionary<string, string>? Map { get; set; }
        public string? Absent { get; set; }
        public string? Label { get; set; }
    }

    private sealed class Provider
    {
        [OptionSetting(IsListItemKey = true)] public string Url { get; set; } = string.Empty;
        [OptionSetting(IsSensitive = true)] public string Token { get; set; } = string.Empty;
    }
}
