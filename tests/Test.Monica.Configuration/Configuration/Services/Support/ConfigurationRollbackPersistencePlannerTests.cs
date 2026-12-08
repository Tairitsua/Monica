using Monica.Configuration.Abstractions;
using NSubstitute;
using Monica.Core.Configuration;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Monica.Configuration.Annotations;
using Monica.Configuration.Binding;
using Monica.Configuration.Models;
using Monica.Configuration.Projection;
using Monica.Configuration.Serialization;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Configuration.Services.Support;

public sealed class ConfigurationRollbackPersistencePlannerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"monica-rollback-barrier-{Guid.NewGuid():N}");

    [Theory]
    [InlineData("{\"Planner\":{}}")]
    [InlineData("{\"Planner\":{\"Child\":{}}}")]
    [InlineData("{\"Planner\":{\"Child\":null}}")]
    public async Task FindRuntimeSourceDriftsAsync_WhenEmptyOrNullProviderHidesLowerValues_ShouldAcceptBoundDefaults(
        string upperJson)
    {
        await WriteInputsAsync(upperJson);
        using var fixture = CreateFixture();

        var drifts = await fixture.Planner.FindRuntimeSourceDriftsAsync(fixture.Definition,
            fixture.Current, TestContext.Current.CancellationToken);

        drifts.Should().BeEmpty();
        fixture.Inspector.GetSourceChain(fixture.Definition, LogicalPath.FromProperties("Child", "Count"))
            .Values.Should().ContainSingle().Which.IsEffective.Should().BeFalse();
    }

    [Fact]
    public async Task FindRuntimeSourceDriftsAsync_WhenMaskedPhysicalSourceChangesWithoutReload_ShouldStillReportProjectionDrift()
    {
        await WriteInputsAsync("{\"Planner\":{}}");
        using var fixture = CreateFixture();
        var before = await fixture.Planner.FindRuntimeSourceDriftsAsync(fixture.Definition,
            fixture.Current, TestContext.Current.CancellationToken);
        before.Should().BeEmpty();
        await File.WriteAllTextAsync(Path.Combine(_directory, "lower.json"),
            "{\"Planner\":{\"retry-floor\":72,\"Child\":{\"Count\":81}}}", TestContext.Current.CancellationToken);

        var drifts = await fixture.Planner.FindRuntimeSourceDriftsAsync(fixture.Definition,
            fixture.Current, TestContext.Current.CancellationToken);

        var drift = drifts.Should().ContainSingle().Which;
        drift.Status.Should().Be(ConfigurationUnifiedVersionApplyMutationStatus.RuntimeOutOfSync);
        drift.SourceKey.Should().Be(fixture.Inspector.GetSources().Single(source => source.PriorityIndex == 0).SourceKey);
        drift.LogicalPath.Should().Be(LogicalPath.Root.ToCanonicalString());
        drift.ExpectedSourceRevision.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SensitiveObjectAndDictionary_PlanOnlyChangedMembersAcrossTwoFiles()
    {
        await WriteInputsAsync("""{"Planner":{"Child":{"Label":"other"},"Map":{"b":"two"}}}""");
        await File.WriteAllTextAsync(Path.Combine(_directory, "lower.json"),
            """{"Planner":{"Child":{"Count":81},"Map":{"a":"one"}}}""", TestContext.Current.CancellationToken);
        using var fixture = CreateFixture();
        var target = System.Text.Json.Nodes.JsonNode.Parse(fixture.Current.Json)!.AsObject();
        target["Child"]!["Count"] = 82;
        target["Map"]!["a"] = "updated";
        var changes = await fixture.Planner.PlanAsync(fixture.Definition, fixture.Current,
            target.ToJsonString(), TestContext.Current.CancellationToken);
        changes.Should().HaveCount(2).And.OnlyContain(change =>
            change.Status == ConfigurationUnifiedVersionApplyMutationStatus.Ready && change.SourceDisplayName == "lower.json");
        changes.Should().Contain(change => change.LogicalPath == "Child.Count" && change.CurrentJson == "81");
    }

    [Theory]
    [InlineData("[]", "[1]")]
    [InlineData("[1,2]", "[2,1]")]
    public async Task DefaultOrLoadedList_DetectsWholeListDrift(string runtimeList, string persistedList)
    {
        var definition = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher()).Scan(typeof(PlannerOptions));
        var inspector = Substitute.For<IConfigurationSourceInspector>();
        var source = new ConfigurationSourceDescriptor { SourceKey = "monica:effective", DisplayName = "store",
            ProviderType = "test", Kind = ConfigurationSourceKind.MonicaEffectiveStore, IsWritable = true };
        var path = LogicalPath.FromProperties("Items");
        inspector.GetSources().Returns(runtimeList == "[]" ? [] : [source]);
        inspector.GetSourceChain(definition, path).Returns(new ConfigurationSourceChain
        {
            DefinitionKey = definition.DefinitionKey, LogicalPath = path, ConfigurationPath = "Planner:Items",
            Values = runtimeList == "[]" ? [] : [new ConfigurationSourceValue { IsEffective = true, Source = source, DisplayValue = runtimeList }]
        });
        var document = new ConfigurationEffectiveValueDocument
            { DefinitionKey = definition.DefinitionKey, Version = 2, Json = $"{{\"Items\":{persistedList}}}" };
        var planner = new ConfigurationRollbackPersistencePlanner(inspector, new ConfigurationJsonFileSourceWriter(),
            new ConfigurationEffectiveValueDocumentEditor(new ConfigurationEffectiveValuePatchEngine(), new ConfigurationStoredValueCodec()),
            new ConfigurationPathProjector(), new MonicaConfigurationProviderAccessor());
        var snapshot = new ConfigurationResolvedEffectiveSnapshot($"{{\"Items\":{runtimeList}}}", 1, document);
        var drifts = await planner.FindRuntimeSourceDriftsAsync(definition, snapshot, TestContext.Current.CancellationToken);
        var drift = drifts.Should().ContainSingle().Which;
        drift.Status.Should().Be(ConfigurationUnifiedVersionApplyMutationStatus.RuntimeOutOfSync);
        drift.CurrentJson.Should().Be(persistedList);
        drift.TargetJson.Should().Be(runtimeList);
    }

    private async Task WriteInputsAsync(string upperJson)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "lower.json"),
            "{\"Planner\":{\"retry-floor\":71,\"Child\":{\"Count\":81}}}", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "upper.json"), upperJson, TestContext.Current.CancellationToken);
    }

    private PlannerFixture CreateFixture()
    {
        var configuration = new ConfigurationBuilder().SetBasePath(_directory)
            .AddShapeAwareJsonFile("lower.json", optional: false, reloadOnChange: false)
            .AddShapeAwareJsonFile("upper.json", optional: false, reloadOnChange: false)
            .Build();
        var definition = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher()).Scan(typeof(PlannerOptions));
        var context = new ConfigurationRuntimeContext();
        context.Capture(configuration);
        var registry = new ConfigurationDefinitionRegistry();
        registry.Register(definition);
        var inspector = new ConfigurationSourceInspector(context, registry, new ConfigurationPathProjector(),
            Options.Create(new ModuleConfigurationOption { IncludeUnmanagedSourceInventoryItems = false }));
        var seeds = ConfigurationValidationTestServices.CreateSeedFactory(context, typeof(PlannerOptions));
        var current = new ConfigurationResolvedEffectiveSnapshot(seeds.CreateEffectiveJson(definition), null, null);
        var planner = new ConfigurationRollbackPersistencePlanner(inspector, new ConfigurationJsonFileSourceWriter(),
            new ConfigurationEffectiveValueDocumentEditor(new ConfigurationEffectiveValuePatchEngine(), new ConfigurationStoredValueCodec()),
            new ConfigurationPathProjector(), new MonicaConfigurationProviderAccessor());
        return new PlannerFixture(configuration, definition, current, inspector, planner);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed record PlannerFixture(IConfigurationRoot Configuration, ConfigurationDefinition Definition,
        ConfigurationResolvedEffectiveSnapshot Current, ConfigurationSourceInspector Inspector,
        ConfigurationRollbackPersistencePlanner Planner) : IDisposable
    {
        public void Dispose() => (Configuration as IDisposable)?.Dispose();
    }

    [Configuration("Planner")]
    private sealed class PlannerOptions
    {
        public PlannerOptions() { }
        [ConfigurationKeyName("retry-floor")]
        public int Minimum { get; set; } = 7;
        [OptionSetting(IsSensitive = true)] public List<int> Items { get; set; } = [];
        [OptionSetting(IsSensitive = true)] public Dictionary<string, string> Map { get; set; } = [];
        [OptionSetting(IsSensitive = true)] public PlannerChild? Child { get; set; } = new();
    }

    private sealed class PlannerChild
    {
        public string? Label { get; set; }
        public int Count { get; set; } = 3;
    }
}
