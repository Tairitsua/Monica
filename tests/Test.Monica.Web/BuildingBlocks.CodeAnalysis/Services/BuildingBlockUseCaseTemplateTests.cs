using System.Reflection;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Modules;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.BuildingBlocks.CodeAnalysis.Models;
using Monica.BuildingBlocks.CodeAnalysis.Services;
using Monica.BuildingBlocks.Models;
using Monica.BuildingBlocks.Services.Support;
using Monica.Repository.Persistence.Abstractions;
using Xunit;

namespace Test.Monica.BuildingBlocks.CodeAnalysis.Services;

public sealed class BuildingBlockUseCaseTemplateTests
{
    [Fact]
    public async Task Compile_WhenConnectedCanonicalUseCaseIsUsed_ShouldExecuteInvariantsAndMatchDiscovery()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sources = ReadExamples().Append(REPOSITORY_PROBE_SOURCE);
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
            assembly.GetTypes()
                .Where(static type => type.Namespace is not null &&
                    (type.Namespace.StartsWith("Domains.Ordering.", StringComparison.Ordinal) ||
                     type.Namespace.StartsWith("Roles.Ordering.", StringComparison.Ordinal)))
                .Select(CreateShape),
            configurationDefinitionRegistry: null);

        var entityUnit = catalog.GetAll<EntityBuildingBlock>().Should().ContainSingle().Which;
        var repositoryUnit = catalog.GetAll<RepositoryBuildingBlock>().Should().ContainSingle().Which;
        repositoryUnit.ClrType.Name.Should().Be("RepositoryOrder");
        var repositoryContract = repositoryUnit.ClrType.GetInterfaces().Single(type => type.Name == "IRepositoryOrder");
        repositoryContract.GetInterfaces().Should().Contain(@interface =>
            @interface.IsGenericType && @interface.GetGenericTypeDefinition() == typeof(IRepository<,>));
        repositoryUnit.EntityType.Should().Be(entityUnit.ClrType);
        repositoryUnit.Dependencies.Should().Contain(entityUnit);
        var command = catalog.GetAll<CommandHandlerBuildingBlock>().Should().ContainSingle().Which;
        var query = catalog.GetAll<QueryHandlerBuildingBlock>().Should().ContainSingle().Which;
        catalog.GetAll<DomainServiceBuildingBlock>().Should().BeEmpty();
        catalog.GetAll().Should().HaveCount(4);

        var classifier = new BuildingBlockSymbolClassifier();
        foreach (var runtimeUnit in catalog.GetAll())
        {
            var sourceUnit = classifier.Classify(compilation.GetTypeByMetadataName(runtimeUnit.Key)!)!;
            sourceUnit.Should().NotBeNull();
            sourceUnit.Kind.Should().Be(Enum.Parse<SourceBuildingBlockKind>(runtimeUnit.Kind.ToString()));
            sourceUnit.ExecutionPoints.Should().Equal(runtimeUnit.ExecutionPoints);
            sourceUnit.HasExplicitMetadata.Should().BeTrue();
            sourceUnit.RequirementIds.Should().Equal(REQUIREMENT_ID);
            sourceUnit.Diagnostics.Should().BeEmpty();
            runtimeUnit.MetadataTitle.Should().Be(sourceUnit.Title);
            runtimeUnit.MetadataDescription.Should().Be(sourceUnit.Description).And.NotBeNullOrWhiteSpace();
            runtimeUnit.RequirementIds.Should().Equal(sourceUnit.RequirementIds);
            runtimeUnit.Tags.Should().Equal(sourceUnit.Tags);
            runtimeUnit.Alerts.Should().BeEmpty();
        }

        var summaryType = assembly.GetType("Domains.Ordering.Models.OrderSummary", throwOnError: true)!;
        classifier.Classify(compilation.GetTypeByMetadataName(summaryType.FullName!)!).Should().BeNull();
        var order = Activator.CreateInstance(entityUnit.ClrType, 41L, "  ORD-41  ")!;
        entityUnit.ClrType.GetProperty("Number")!.GetValue(order).Should().Be("ORD-41");
        var probeType = assembly.GetType("TemplateVerification.RepositoryProbe", throwOnError: true)!;
        var repository = Activator.CreateInstance(probeType, order)!;
        command.ConstructorParameterTypes.Should().Equal(repositoryContract);
        query.ConstructorParameterTypes.Should().Equal(repositoryContract);
        var approveOrder = Activator.CreateInstance(command.ClrType, repository)!;
        var getOrder = Activator.CreateInstance(query.ClrType, repository)!;

        var approval = (Result)await InvokeOperationAsync(approveOrder, "ApproveOrderAsync", 41L, cancellationToken);
        approval.IsSuccess().Should().BeTrue();
        entityUnit.ClrType.GetProperty("IsApproved")!.GetValue(order).Should().Be(true);
        probeType.GetProperty("LastToken")!.GetValue(repository).Should().Be(cancellationToken);

        Func<Task> repeatedApproval = async () =>
        {
            _ = await InvokeOperationAsync(approveOrder, "ApproveOrderAsync", 41L, cancellationToken);
        };
        await repeatedApproval.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Order is already approved.");
        ((IEnumerable<long>)probeType.GetProperty("LoadedIds")!.GetValue(repository)!)
            .Should().Equal(41L, 41L);

        var queryResult = await InvokeOperationAsync(getOrder, "GetOrderAsync", 41L, cancellationToken);
        ((IResultEnvelope)queryResult).Status.Should().Be(ResultStatus.Ok);
        var summary = queryResult.GetType().GetProperty("Data")!.GetValue(queryResult)!;
        summary.GetType().Should().Be(summaryType);
        summaryType.GetProperty("Number")!.GetValue(summary).Should().Be("ORD-41");
        summaryType.GetProperty("IsApproved")!.GetValue(summary).Should().Be(true);

        var missingResult = await InvokeOperationAsync(getOrder, "GetOrderAsync", 99L, cancellationToken);
        ((IResultEnvelope)missingResult).Status.Should().Be(ResultStatus.NotFound);
    }

    private static async Task<object> InvokeOperationAsync(object operation, string method, long id,
        CancellationToken cancellationToken)
    {
        var task = (Task)operation.GetType().GetMethod(method)!.Invoke(operation, [id, cancellationToken])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static IEnumerable<string> ReadExamples()
    {
        using var resource = typeof(BuildingBlockUseCaseTemplateTests).Assembly.GetManifestResourceStream(
            "BuildingBlockTemplates.ConnectedUseCase.md")
            ?? throw new InvalidOperationException("Connected use-case template resource is missing.");
        using var reader = new StreamReader(resource);
        var blocks = Regex.Matches(reader.ReadToEnd(), @"(?ms)^```csharp\r?\n(?<code>.*?)^```");
        blocks.Should().HaveCount(5);
        return blocks.Select(block => block.Groups["code"].Value.Replace(
            "$RequirementId$", REQUIREMENT_ID, StringComparison.Ordinal)).ToArray();
    }

    private static CSharpCompilation CreateCompilation(IEnumerable<string> sources, CancellationToken cancellationToken)
    {
        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var projectAssemblies = new[]
        {
            typeof(IRepository<>).Assembly.Location,
            typeof(CommandHandler).Assembly.Location,
            typeof(DbContext).Assembly.Location,
            typeof(Result).Assembly.Location,
            typeof(BuildingBlockMetadataAttribute).Assembly.Location,
            typeof(ICachedServiceProvider).Assembly.Location
        };
        var references = trustedAssemblies.Concat(projectAssemblies)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create(
            "CanonicalBuildingBlockUseCaseTemplate",
            sources.Select(source => CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview),
                cancellationToken: cancellationToken)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static BusinessTypeShape CreateShape(Type type)
        => (BusinessTypeShape)Activator.CreateInstance(
            typeof(BusinessTypeShape),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [type],
            culture: null)!;

    private const string REQUIREMENT_ID = "template-test.order-approval";

    private const string REPOSITORY_PROBE_SOURCE = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Domains.Ordering.Entities;
        using Domains.Ordering.Repositories;
        using Domains.Ordering.Models;

        namespace TemplateVerification;

        public sealed class RepositoryProbe(Order order) : IRepositoryOrder
        {
            public List<long> LoadedIds { get; } = [];
            public CancellationToken LastToken { get; private set; }

            public void Add(Order value) => throw new NotSupportedException();
            public void AddRange(IEnumerable<Order> values) => throw new NotSupportedException();
            public void Remove(Order value) => throw new NotSupportedException();
            public void RemoveRange(IEnumerable<Order> values) => throw new NotSupportedException();

            public Task<Order?> FindAsync(long id, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LastToken = cancellationToken;
                LoadedIds.Add(id);
                return Task.FromResult<Order?>(id == order.Id ? order : null);
            }

            public async Task<Order> GetAsync(long id, CancellationToken cancellationToken = default)
                => await FindAsync(id, cancellationToken) ?? throw new InvalidOperationException("Missing order.");

            public Task<OrderSummary?> FindSummaryAsync(long id, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LastToken = cancellationToken;
                return Task.FromResult<OrderSummary?>(id == order.Id
                    ? new OrderSummary(order.Id, order.Number, order.IsApproved)
                    : null);
            }
        }
        """;
}
