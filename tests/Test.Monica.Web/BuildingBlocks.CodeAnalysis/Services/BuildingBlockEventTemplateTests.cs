using System.Reflection;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Events;
using Monica.Modules;
using Monica.ApplicationModel.Annotations;
using Monica.BuildingBlocks.CodeAnalysis.Models;
using Monica.BuildingBlocks.CodeAnalysis.Services;
using Monica.BuildingBlocks.Models;
using Monica.BuildingBlocks.Services.Support;
using Xunit;

namespace Test.Monica.BuildingBlocks.CodeAnalysis.Services;

public sealed class BuildingBlockEventTemplateTests
{
    [Fact]
    public void Compile_WhenCanonicalEventTemplatesUseEventBusAndApplicationModel_ShouldDiscoverConnectedBuildingBlocks()
    {
        var sources = new[]
        {
            ReadExample("BuildingBlockTemplates.Events.md", "Domain Event"),
            ReadExample("BuildingBlockTemplates.Handlers.md", "Distributed Handler Example"),
            ReadExample("BuildingBlockTemplates.Handlers.md", "Local Handler Example"),
            COLLABORATOR_SOURCE
        };
        var cancellationToken = TestContext.Current.CancellationToken;
        var compilation = CreateCompilation(sources, cancellationToken);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: cancellationToken);
        result.Diagnostics.Where(static diagnostic =>
                diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Should().BeEmpty();

        var assembly = Assembly.Load(stream.ToArray());
        var options = new ModuleBuildingBlocksOption();
        options.Naming.Enabled = true;
        var catalog = BuildingBlockCatalog.CreateAnalyzed(
            options,
            options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance,
            assembly.GetTypes().Select(CreateShape),
            configurationDefinitionRegistry: null);

        var eventUnit = catalog.GetAll<DomainEventBuildingBlock>().Should().ContainSingle().Which;
        var distributedUnit = catalog.GetAll<DistributedEventHandlerBuildingBlock>().Should().ContainSingle().Which;
        var localUnit = catalog.GetAll<LocalEventHandlerBuildingBlock>().Should().ContainSingle().Which;
        typeof(IDomainEvent).IsAssignableFrom(eventUnit.ClrType).Should().BeTrue();
        eventUnit.ClrType.Name.Should().Be("EventOrderApproved");
        eventUnit.ClrType.Namespace.Should().Be("Platform.Protocol.Domains.Ordering.Events");
        EventNameAttribute.GetNameOrDefault(eventUnit.ClrType).Should().Be("ordering.order-approved");
        distributedUnit.ClrType.GetInterfaces().Should().Contain(typeof(IDistributedEventHandler<>).MakeGenericType(eventUnit.ClrType));
        localUnit.ClrType.GetInterfaces().Should().Contain(typeof(ILocalEventHandler<>).MakeGenericType(eventUnit.ClrType));
        distributedUnit.EventType.Should().Be(eventUnit.ClrType);
        localUnit.EventType.Should().Be(eventUnit.ClrType);
        distributedUnit.Dependencies.Should().Contain(eventUnit);
        localUnit.Dependencies.Should().Contain(eventUnit);
        catalog.GetAll().Should().HaveCount(3);

        var classifier = new BuildingBlockSymbolClassifier();
        foreach (var runtimeUnit in catalog.GetAll())
        {
            var symbol = compilation.GetTypeByMetadataName(runtimeUnit.Key)!;
            var sourceUnit = classifier.Classify(symbol);
            sourceUnit.Should().NotBeNull();
            sourceUnit!.Kind.Should().Be(
                Enum.Parse<SourceBuildingBlockKind>(runtimeUnit.Kind.ToString()));
            sourceUnit.ExecutionPoints.Should().Equal(runtimeUnit.ExecutionPoints);
            sourceUnit.HasExplicitMetadata.Should().BeTrue();
            sourceUnit.Owner.Should().BeNull();
            sourceUnit.RequirementIds.Should().Equal("ORD-REQ-001");
            sourceUnit.Diagnostics.Should().BeEmpty();
            if (runtimeUnit is DistributedEventHandlerBuildingBlock or LocalEventHandlerBuildingBlock)
            {
                sourceUnit.Dependencies.Should().Contain(dependency =>
                    dependency.Symbol.GetRuntimeName() == eventUnit.Key);
            }

            runtimeUnit.HasExplicitMetadata.Should().BeTrue();
            runtimeUnit.Owner.Should().Be(sourceUnit.Owner);
            runtimeUnit.RequirementIds.Should().Equal(sourceUnit.RequirementIds);
            runtimeUnit.MetadataTitle.Should().Be(sourceUnit.Title);
            runtimeUnit.MetadataDescription.Should().Be(sourceUnit.Description).And.NotBeNullOrWhiteSpace();
            runtimeUnit.Tags.Should().Equal(sourceUnit.Tags).And.Equal("ordering", "approval");
            runtimeUnit.Alerts.Should().BeEmpty();
        }
    }

    private static string ReadExample(string resourceName, string sectionName)
    {
        using var resource = typeof(BuildingBlockEventTemplateTests).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Template resource '{resourceName}' is missing.");
        using var reader = new StreamReader(resource);
        var section = Regex.Match(
            reader.ReadToEnd(),
            $@"(?ms)^## {Regex.Escape(sectionName)}\r?\n(?<body>.*?)(?=^## |\z)");
        section.Success.Should().BeTrue($"the template must contain its {sectionName} example");
        var block = Regex.Match(section.Groups["body"].Value, @"(?ms)^```csharp\r?\n(?<code>.*?)^```");
        block.Success.Should().BeTrue($"{sectionName} must provide executable C# guidance");
        var source = block.Groups["code"].Value;
        var placeholders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["$ContractNamespace$"] = "Platform.Protocol.Domains.Ordering",
            ["$ApplicationNamespace$"] = "Roles.Ordering",
            ["$DomainNamespace$"] = "Domains.Ordering",
            ["$SubdomainTag$"] = "ordering",
            ["$FeatureTag$"] = "approval",
            ["$RequirementId$"] = "ORD-REQ-001"
        };
        foreach (var (placeholder, value) in placeholders)
        {
            source = source.Replace(placeholder, value, StringComparison.Ordinal);
        }

        Regex.IsMatch(source, @"\$[A-Za-z][A-Za-z0-9]*\$").Should().BeFalse("every template input must be supplied");
        return source;
    }

    private static CSharpCompilation CreateCompilation(IEnumerable<string> sources, CancellationToken cancellationToken)
    {
        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(static path => !Path.GetFileName(path).StartsWith("Monica.", StringComparison.OrdinalIgnoreCase));
        var projectAssemblies = new[]
        {
            typeof(BusinessTypeShape).Assembly.Location,
            typeof(IDomainEvent).Assembly.Location,
            typeof(BuildingBlockMetadataAttribute).Assembly.Location,
            typeof(ICachedServiceProvider).Assembly.Location
        };
        var references = trustedAssemblies.Concat(projectAssemblies)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create(
            "CanonicalBuildingBlockEventTemplates",
            sources.Select(source => CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview),
                cancellationToken: cancellationToken)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static BusinessTypeShape CreateShape(Type type)
        => (BusinessTypeShape)Activator.CreateInstance(
            typeof(BusinessTypeShape),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [type],
            culture: null)!;

    private const string COLLABORATOR_SOURCE = """
        global using System;
        global using System.Threading;
        global using System.Threading.Tasks;

        namespace Domains.Ordering.DomainServices;

        public sealed class DomainServiceNotifyWarehouse
        {
            public Task ExecuteAsync(long orderId, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }

        public sealed class DomainServiceRefreshReadModel
        {
            public Task ExecuteAsync(long orderId, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }
        """;
}
