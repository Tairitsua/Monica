using System.Reflection;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Configuration.Annotations;
using Monica.Core.Execution;
using Monica.Core.HostedService;
using Monica.Core.HostedService.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.TypeDiscovery.Models;
using Monica.EventBus;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Events;
using Monica.DataChannel.Abstractions;
using Monica.JobScheduler.Seeder;
using Monica.JobScheduler.Seeder.Abstractions;
using Monica.JobScheduler;
using Monica.JobScheduler.Abstractions;
using Monica.Modules;
using Monica.ApplicationModel.Annotations;
using Monica.BuildingBlocks.CodeAnalysis.Models;
using Monica.BuildingBlocks.CodeAnalysis.Services;
using Monica.BuildingBlocks.Models;
using Monica.BuildingBlocks.Services.Support;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Services;
using Monica.Application.Abstractions;
using Xunit;

namespace Test.Monica.BuildingBlocks.CodeAnalysis.Services;

public sealed class BuildingBlockSymbolClassifierParityTests
{
    [Fact]
    public void Classify_WhenGivenTheSameCompiledTypes_ShouldMatchRuntimeCatalog()
    {
        var compilation = CreateCompilation(CLASSIFICATION_SOURCE);
        var classifier = new BuildingBlockSymbolClassifier();
        var sourceUnits = GetDeclaredTypes(compilation.Assembly.GlobalNamespace)
            .Select(classifier.Classify)
            .Where(static candidate => candidate is not null)
            .Select(static candidate => candidate!)
            .ToDictionary(
                static candidate => candidate.Symbol.GetRuntimeName(),
                static candidate => new Classification(candidate.Kind, candidate.ExecutionPoints),
                StringComparer.Ordinal);
        var options = new ModuleBuildingBlocksOption();
        options.Naming.Enabled = true;
        options.Naming.Mode = BuildingBlockNamingMode.Warning;
        var runtimeCatalog = new BuildingBlockCatalog(
            options,
            options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance);
        var assembly = EmitAndLoad(compilation);

        runtimeCatalog.Discover(assembly.GetTypes()
            .Where(static type => !type.IsDefined(
                typeof(ExcludeFromBusinessTypeDiscoveryAttribute),
                inherit: false))
            .Select(CreateShape));
        var runtimeUnits = runtimeCatalog.GetAll().ToDictionary(
            static unit => unit.Key,
            static unit => new Classification(ToSourceType(unit.Kind), unit.ExecutionPoints),
            StringComparer.Ordinal);

        sourceUnits.Should().BeEquivalentTo(runtimeUnits);
        var nativeStore = runtimeCatalog.GetAll<RepositoryBuildingBlock>()
            .Single(unit => unit.ClrType.Name == "NativeStore");
        nativeStore.EntityType.Name.Should().Be("SampleEntity");
        nativeStore.Alerts.Should().Contain(alert => alert.Source == "NamingConvention");
        sourceUnits["Samples.IOrderingCommandApi"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.ApplicationContract, []));
        sourceUnits["Samples.QueryHandlerDownload"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.QueryHandler, [ApplicationExecutionPoints.Operation.Value]));
        sourceUnits["Samples.CommandHandlerRun"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.CommandHandler, [ApplicationExecutionPoints.Operation.Value]));
        sourceUnits["Samples.QueryHandlerGetOrder"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.QueryHandler, [ApplicationExecutionPoints.Operation.Value]));
        sourceUnits["Samples.CommandHandlerSubmit"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.CommandHandler, [ApplicationExecutionPoints.Operation.Value]));
        sourceUnits["Samples.ResourceOrder"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.ResourceService, [ApplicationExecutionPoints.Operation.Value]));
        sourceUnits.Should().NotContainKey("Samples.HandwrittenClient");
        sourceUnits.Should().NotContainKey("Samples.StandaloneService");
        sourceUnits.Should().NotContainKey("Samples.CommandHandlerLookalike");
        sourceUnits.Should().NotContainKey("Samples.SampleRequest");
        sourceUnits.Should().NotContainKey("Monica.Generated.ContractProxy");
        sourceUnits["Samples.SampleSeeder"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.Seeder,
            [SeederExecutionPoints.Run.Value]));
        sourceUnits["Samples.SampleChannelSetup"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.DataChannelSetup, []));
        runtimeCatalog.GetAll<DataChannelSetupBuildingBlock>().Single().Methods
            .Should().ContainSingle(method => method.MethodName == nameof(IDataChannelSetup.Setup));
        sourceUnits["Samples.SamplePlainHostedService"].ExecutionPoints.Should().BeEmpty();
        sourceUnits["Samples.SampleEvent"].Kind.Should().Be(SourceBuildingBlockKind.DomainEvent);
        sourceUnits["Samples.RepositorySampleEntity"].Kind.Should().Be(SourceBuildingBlockKind.Repository);
        sourceUnits["Samples.NativeStore"].Kind.Should().Be(SourceBuildingBlockKind.Repository);
        sourceUnits["Samples.SampleBatchHandler"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.DistributedEventHandler, [EventBusExecutionPoints.DistributedBatchHandler.Value]));
        sourceUnits["Samples.SampleMonicaHostedService"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.HostedService,
            [
                HostedServiceExecutionPoints.Start.Value,
                HostedServiceExecutionPoints.Stop.Value,
                HostedServiceExecutionPoints.WorkItem.Value
            ]));
        sourceUnits["Samples.SampleMonicaBackgroundService"].Should().BeEquivalentTo(new Classification(
            SourceBuildingBlockKind.HostedService,
            [
                HostedServiceExecutionPoints.Start.Value,
                HostedServiceExecutionPoints.Stop.Value,
                HostedServiceExecutionPoints.WorkItem.Value
            ]));
        sourceUnits.Should().NotContainKey("Samples.SampleExcludedDomainService");
        sourceUnits["Samples.SampleIncludedDerivedDomainService"].Kind.Should()
            .Be(SourceBuildingBlockKind.DomainService);
        sourceUnits["Samples.SampleConfigurationBase"].Kind.Should()
            .Be(SourceBuildingBlockKind.Configuration);
        sourceUnits.Should().NotContainKey("Samples.SampleInheritedConfiguration");
        sourceUnits.Values.Select(static unit => unit.Kind).Distinct().Should()
            .BeEquivalentTo(BuildingBlockSourceAnalysisContract.DiscoverableKinds);
    }

    [Fact]
    public void Classify_WhenDiscoveryControlAttributesDifferByInheritance_ShouldMatchRuntimeRules()
    {
        var compilation = CreateCompilation(CLASSIFICATION_SOURCE);
        var classifier = new BuildingBlockSymbolClassifier();

        classifier.Classify(GetType(compilation, "Samples.SampleExcludedDomainService")).Should().BeNull();
        classifier.Classify(GetType(compilation, "Samples.SampleIncludedDerivedDomainService"))!.Kind.Should()
            .Be(SourceBuildingBlockKind.DomainService);
        classifier.Classify(GetType(compilation, "Samples.SampleConfigurationBase"))!.Kind.Should()
            .Be(SourceBuildingBlockKind.Configuration);
        classifier.Classify(GetType(compilation, "Samples.SampleInheritedConfiguration")).Should().BeNull();
    }

    [Fact]
    public void SourceTypeContract_ShouldMatchRuntimeBuildingBlockTypeNamesAndValues()
    {
        Enum.GetValues<SourceBuildingBlockKind>()
            .Select(static type => new { Name = type.ToString(), Value = (int)type })
            .Should().Equal(Enum.GetValues<BuildingBlockKind>()
                .Select(static type => new { Name = type.ToString(), Value = (int)type }));
    }

    [Fact]
    public void Classify_WhenMetadataAndRequirementsRepeat_ShouldNormalizeArchitectureContext()
    {
        var compilation = CreateCompilation(CLASSIFICATION_SOURCE);
        var classifier = new BuildingBlockSymbolClassifier();

        var candidate = classifier.Classify(GetType(compilation, "Samples.CommandHandlerRun"));

        candidate.Should().NotBeNull();
        candidate!.Title.Should().Be("Custom command");
        candidate.Description.Should().Be("Coordinates a custom command.");
        candidate.Owner.Should().Be("Flight Team");
        candidate.Tags.Should().Equal("flight", "command");
        candidate.RequirementIds.Should().Equal("FIPS-FLIGHT-001", "FIPS-FLIGHT-002", "FIPS-FLIGHT-003");
        candidate.HasExplicitMetadata.Should().BeTrue();
        candidate.ExecutionPoints.Should().Equal(ApplicationExecutionPoints.Operation.Value);
        candidate.ApplicationContract!.Name.Should().Be("IOrderingCommandApi");
        var actions = BuildingBlockMemberReader.ReadOperations(candidate.Symbol, Path.GetTempPath(), candidate.Kind);
        var entry = Assert.Single(actions);
        Assert.Equal("RunAsync", entry.Name);
        Assert.Equal(["FIPS-FLIGHT-003"], entry.RequirementIds);
        Assert.Equal("IOrderingQueryApi", classifier.Classify(GetType(compilation, "Samples.QueryHandlerGetOrder"))!.ApplicationContract!.Name);
        Assert.Null(classifier.Classify(GetType(compilation, "Samples.QueryHandlerDownload"))!.ApplicationContract);
        candidate.Dependencies.Select(dependency => dependency.Symbol.Name).Should().Contain("SampleDomainService");
        classifier.Classify(GetType(compilation, "Samples.SampleContractCaller"))!
            .Dependencies.Select(dependency => dependency.Symbol.Name).Should().Contain("IOrderingCommandApi");
        classifier.Classify(GetType(compilation, "Samples.AbstractDomainService")).Should().BeNull();
        classifier.Classify(GetType(compilation, "Samples.GenericDomainService`1")).Should().BeNull();
    }

    private static CSharpCompilation CreateCompilation(string source)
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var projectAssemblies = new[]
        {
            typeof(DbContext).Assembly.Location,
            typeof(IServiceScopeFactory).Assembly.Location,
            typeof(IHostedService).Assembly.Location,
            typeof(ILogger).Assembly.Location,
            typeof(NullLogger).Assembly.Location,
            typeof(IOptions<>).Assembly.Location,
            typeof(DomainService).Assembly.Location,
            typeof(BuildingBlockMetadataAttribute).Assembly.Location,
            typeof(ConfigurationAttribute).Assembly.Location,
            typeof(IDataChannelSetup).Assembly.Location,
            typeof(ExcludeFromBusinessTypeDiscoveryAttribute).Assembly.Location,
            typeof(MoHostedService).Assembly.Location,
            typeof(IDomainEvent).Assembly.Location,
            typeof(ISeeder).Assembly.Location,
            typeof(IJob).Assembly.Location,
            typeof(IEntity).Assembly.Location,
            typeof(IRepository<>).Assembly.Location,
            typeof(IDistributedEventHandler<>).Assembly.Location
        };
        var references = trustedAssemblies.Concat(projectAssemblies)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create(
            "BuildingBlockClassificationParitySamples",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview),
                Path.Combine(Path.GetTempPath(), "ClassificationSamples.cs"))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static Assembly EmitAndLoad(Compilation compilation)
    {
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        emit.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty();
        stream.Position = 0;
        return Assembly.Load(stream.ToArray());
    }

    private static BusinessTypeShape CreateShape(Type type)
    {
        return (BusinessTypeShape)(Activator.CreateInstance(
            typeof(BusinessTypeShape),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [type],
            culture: null)
            ?? throw new InvalidOperationException($"Could not create a business-type shape for {type.FullName}."));
    }

    private static IEnumerable<INamedTypeSymbol> GetDeclaredTypes(INamespaceSymbol namespaceSymbol)
    {
        return namespaceSymbol.GetTypeMembers()
            .Concat(namespaceSymbol.GetNamespaceMembers().SelectMany(GetDeclaredTypes));
    }

    private static INamedTypeSymbol GetType(Compilation compilation, string metadataName)
        => compilation.GetTypeByMetadataName(metadataName)
           ?? throw new InvalidOperationException($"Test type '{metadataName}' was not compiled.");

    private sealed record Classification(
        SourceBuildingBlockKind Kind,
        IReadOnlyList<string> ExecutionPoints);

    private static SourceBuildingBlockKind ToSourceType(BuildingBlockKind type)
        => Enum.Parse<SourceBuildingBlockKind>(type.ToString());

    private const string CLASSIFICATION_SOURCE = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.EntityFrameworkCore;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Microsoft.Extensions.Logging;
        using Microsoft.Extensions.Options;
        using Monica.Configuration.Annotations;
        using Monica.Core.HostedService.Abstractions;
        using Monica.Core.Modularity.Annotations;
        using Monica.DataChannel.Abstractions;
        using Monica.EventBus.Abstractions.Handlers;
        using Monica.EventBus.Events;
        using Monica.JobScheduler.Seeder.Abstractions;
        using Monica.JobScheduler.Abstractions;
        using Monica.Modules;
        using Monica.ApplicationModel.Annotations;
        using Monica.Repository.Entity.Abstractions;
        using Monica.Repository.Persistence.Abstractions;
        using Monica.Repository.Persistence.Services;
        using Monica.Application.Abstractions;
        using Monica.Core.Results;
        using Monica.Core.Execution;

        namespace Monica.Generated
        {
            public sealed class ContractProxy : Samples.IOrderingCommandApi
            {
                public Task<Result<string>> RunAsync(Samples.SampleRequest request, CancellationToken cancellationToken)
                    => Task.FromResult(Result.Success("proxy"));
            }
        }

        namespace Samples
        {
        public sealed class SampleRequest { }

        [ApplicationContract("Ordering", OperationIntent.Command)]
        public interface IOrderingCommandApi
        {
            [LocalOnly]
            Task<Result<string>> RunAsync(SampleRequest request, CancellationToken cancellationToken);
        }

        public sealed class HandwrittenClient : IOrderingCommandApi
        {
            public Task<Result<string>> RunAsync(SampleRequest request, CancellationToken cancellationToken)
                => throw new NotImplementedException();
        }

        public sealed class StandaloneService : ApplicationService;
        [BuildingBlockMetadata("Helper")] public sealed class CommandHandlerLookalike;

        [ApplicationContract("Ordering", OperationIntent.Query)]
        public interface IOrderingQueryApi
        {
            Task<Result<int>> GetOrderAsync(int id);
        }

        public sealed class QueryHandlerGetOrder : QueryHandler<IOrderingQueryApi>
        {
            [PublicHttp(ApiHttpMethod.Get, "orders/{id}")]
            public Task<Result<int>> GetOrderAsync(int id) => Task.FromResult(Result.Success(id));
        }

        public sealed class CommandHandlerSubmit : CommandHandler
        {
            [PublicHttp(ApiHttpMethod.Post, "orders/submit")]
            public Task<Result> SubmitAsync() => Task.FromResult(Result.Success());
        }

        public sealed class ResourceOrder : ResourceService
        {
            [QueryOperation, PublicHttp(ApiHttpMethod.Get, "orders")]
            public Task<Result<int[]>> ListAsync() => Task.FromResult(Result.Success(Array.Empty<int>()));

            [CommandOperation, PublicHttp(ApiHttpMethod.Post, "orders")]
            public Task<Result> CreateAsync(SampleRequest input) => Task.FromResult(Result.Success());
        }

        public sealed class QueryHandlerDownload : QueryHandler
        {
            [PublicHttp(ApiHttpMethod.Get, "sample-download")]
            public Task<Result<byte[]>> DownloadAsync(CancellationToken cancellationToken)
                => Task.FromResult(Result.Success(Array.Empty<byte>()));
        }

        [BuildingBlockMetadata("  Custom command  ", Owner = " Flight Team ",
            Description = " Coordinates a custom command. ", Tags = [" flight ", "FLIGHT", "command"])]
        [BuildingBlockRequirement(" FIPS-FLIGHT-001 ")]
        [BuildingBlockRequirement("fips-flight-001")]
        [BuildingBlockRequirement("FIPS-FLIGHT-002")]
        public sealed class CommandHandlerRun(SampleDomainService service) : CommandHandler<IOrderingCommandApi>
        {
            [BuildingBlockRequirement("NOT-AN-ENTRY")]
            private SampleDomainService Resolve() => service;

            [BuildingBlockRequirement("STATIC-HELPER")]
            public static void Check() { }

            [BuildingBlockRequirement(" FIPS-FLIGHT-003 ")]
            public Task<Result<string>> RunAsync(SampleRequest request, CancellationToken cancellationToken)
                => throw new NotImplementedException();
        }

        public sealed class SampleContractCaller(IOrderingCommandApi contract) : DomainService
        {
            public Task<Result<string>> ExecuteAsync(SampleRequest request, CancellationToken cancellationToken)
                => contract.RunAsync(request, cancellationToken);
        }

        [Configuration(DisplayName = "Options")] public sealed class SampleOptions { }
        [Configuration(DisplayName = "Base options")] public class SampleConfigurationBase { }
        public sealed class SampleInheritedConfiguration : SampleConfigurationBase { }
        public sealed record SampleEvent : IDomainEvent;
        public sealed class SampleDistributedHandler : IDistributedEventHandler<SampleEvent>
        {
            public Task HandleEventAsync(SampleEvent eventData, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }
        public sealed class SampleLocalHandler : ILocalEventHandler<SampleEvent>
        {
            public Task HandleEventAsync(SampleEvent eventData, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }
        public sealed class SampleBatchHandler : IDistributedBatchEventHandler<SampleEvent>
        {
            public Task HandleBatchAsync(System.Collections.Generic.IReadOnlyList<SampleEvent> events,
                CancellationToken cancellationToken) => Task.CompletedTask;
        }
        public sealed class SampleEntity : Entity<int> { }
        public sealed class SampleDbContext(
            DbContextOptions<SampleDbContext> options,
            IServiceProvider services)
            : RepositoryDbContext<SampleDbContext>(options, services) { }
        public interface ISampleStore : IRepository<SampleEntity> { }
        public sealed class RepositorySampleEntity(SampleDbContext context)
            : EfRepository<SampleDbContext, SampleEntity>(context), ISampleStore { }
        public sealed class NativeStore(SampleDbContext context)
            : EfRepository<SampleDbContext, SampleEntity>(context) { }
        public sealed class SampleDomainService : DomainService { }
        [ExcludeFromBusinessTypeDiscovery]
        public sealed class SampleExcludedDomainService : DomainService { }
        [ExcludeFromBusinessTypeDiscovery]
        public abstract class SampleExcludedDomainServiceBase : DomainService { }
        public sealed class SampleIncludedDerivedDomainService : SampleExcludedDomainServiceBase { }
        public abstract class AbstractDomainService : DomainService { }
        public sealed class GenericDomainService<T> : DomainService { }
        [Monica.JobScheduler.Annotations.JobConfig(CronSchedule = "* * * * * *")]
        public sealed class SampleRecurringJob : IJob
        {
            public Task ExecuteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
        public sealed class SampleTriggeredJob : IJob<SampleRequest>
        {
            public Task ExecuteAsync(SampleRequest parameters, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }
        public sealed class SampleSeeder : ISeeder
        {
            public Task SeedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
        public sealed class SampleChannelSetup : IDataChannelSetup
        {
            public SampleChannelSetup() => throw new InvalidOperationException();
            public void Setup(IDataChannelRegistrar channels) => throw new InvalidOperationException();
        }
        public sealed class SamplePlainHostedService : IHostedService
        {
            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
        public sealed class SampleMonicaHostedService(
            IServiceScopeFactory scopeFactory,
            ILogger<SampleMonicaHostedService> logger)
            : MoHostedService(scopeFactory, logger)
        {
        }
        public sealed class SampleMonicaBackgroundService(
            IOptions<ModuleHostedServiceOption> options,
            IServiceScopeFactory scopeFactory,
            ILogger<SampleMonicaBackgroundService> logger)
            : MoBackgroundService(options, scopeFactory, logger)
        {
            protected override Task ExecuteBackgroundAsync(CancellationToken stoppingToken) => Task.CompletedTask;
        }
        }
        """;
}
