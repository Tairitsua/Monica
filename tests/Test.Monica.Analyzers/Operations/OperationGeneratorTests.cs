using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Monica.Generators.Operations;
using Xunit;

namespace Test.Monica.Generators.Operations;

public sealed class OperationGeneratorTests
{
    private const string Prelude = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Monica.ApplicationModel.Annotations;
        using Monica.Core.Execution;
        using Monica.Core.Results;

        """;

    private const string RolePrelude = Prelude + """
        using Monica.Application.Abstractions;
        [assembly: ApplicationRole("sales.orders", "Sales")]

        """;

    private const string Contract = """
        [ApplicationContract("Sales", OperationIntent.Query)]
        public interface ISalesQueryApi
        {
            [LocalOnly]
            Task<Result<int>> CountAsync();
            [Operation(Id = "Sales.Query.Published", Placement = OperationPlacement.ActiveOwner)]
            Task<Result<string>> ReadAsync(int id, Input input, CancellationToken ct = default);
        }
        [ApplicationContract("Sales", OperationIntent.Command)]
        public interface ISalesCommandApi
        {
            Task<Result> SubmitAsync(CancellationToken ct = default);
        }
        public sealed record Input(string Name);
        """;

    private const string Orders = """
        internal sealed class QueryHandlerRead : QueryHandler<ISalesQueryApi>
        {
            [PublicHttp(ApiHttpMethod.Post, "sales/{id}")]
            public Task<Result<string>> ReadAsync(int id, Input input, CancellationToken ct) => Task.FromResult(Result.Success(input.Name));
        }
        internal sealed class CommandHandlerSubmit : CommandHandler<ISalesCommandApi>
        {
            public Task<Result> SubmitAsync(CancellationToken ct) => Task.FromResult(Result.Success());
        }
        """;

    private const string Reporting = """
        internal sealed class QueryHandlerCount : QueryHandler<ISalesQueryApi>
        {
            public Task<Result<int>> CountAsync() => Task.FromResult(Result.Success(0));
        }
        """;

    private const string Host = Prelude + """
        [assembly: ApplicationHost]
        public sealed class Consumer(ISalesQueryApi orders)
        {
            public Task<Result<int>> CountAsync() => orders.CountAsync();
            public Task<Result<string>> ReadAsync() => orders.ReadAsync(3, new Input("report"));
        }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Generate_WhenTwoRolesImplementOneApi_ShouldJoinOwnersEvenWhenOneRoleIsNotPackaged(bool selective)
    {
        var protocol = GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract);
        var api = Reference(protocol);
        var clients = protocol.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("IApplicationClient<", clients);
        Assert.Contains("WithTransaction", clients);
        Assert.DoesNotContain("QueryHandlerRead", clients);
        Assert.DoesNotContain("sales.orders", clients);
        Assert.DoesNotContain("sales/{id}", clients);
        Assert.Contains("_monica/internal/v1/Sales.Query.Published", clients);
        Assert.Contains("_monica/internal/v1/Sales.Command.Submit", clients);
        Assert.DoesNotContain("_monica/internal/v1/Sales.Query.Count", clients);

        var orders = Generate("Sales.Orders", RolePrelude + Orders, api);
        var reports = Generate("Sales.Reporting", RolePrelude.Replace("sales.orders", "sales.reporting") + Reporting, api);
        var domain = Generate("Sales.Domain", Prelude + "[assembly: ApplicationDomain(\"Sales\")]");
        var source = orders.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("input.Item1, input.Item2", source);
        Assert.Contains("OperationExecutionBinding<", source);
        Assert.Contains("sales/{id}", source);
        Assert.DoesNotContain("IApplicationClient<", source);

        var references = new List<MetadataReference> { api, Reference(reports), Reference(domain) };
        if (selective)
        {
            var catalog = GeneratorTestHarness.RunCatalog("Sales.Catalog", [api],
                [Export(domain), Export(orders), Export(reports)]);
            references.Add(Reference(catalog));
        }
        else references.Add(Reference(orders));

        var host = Generate("Sales.Host", Host, [.. references]);
        _ = Reference(host);
        var manifest = host.GeneratedSources["GeneratedApplicationManifest.g.cs"];
        Assert.Contains("Operations_Sales_Protocol", manifest);
        Assert.Contains("Operations_Sales_Reporting", manifest);
        Assert.Equal(!selective, manifest.Contains("Operations_Sales_Orders", StringComparison.Ordinal));
        Assert.Contains("""{ "Sales.Query.Count", "sales.reporting" }""", manifest);
        Assert.Contains("""{ "Sales.Query.Published", "sales.orders" }""", manifest);
        Assert.Contains("""{ "Sales.Command.Submit", "sales.orders" }""", manifest);
        var calls = host.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("""new("Sales.Host", "Consumer", "Sales.Query.Count")""", calls);
        Assert.Contains("""new("Sales.Host", "Consumer", "Sales.Query.Published")""", calls);
        AssertDeterministic(host);
    }

    [Fact]
    public void Generate_WhenAnApiMethodIsUnclaimed_ShouldFailCompleteAndSelectiveCatalogs()
    {
        var api = Reference(GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract));
        var orders = Generate("Sales.Orders", RolePrelude + Orders, api);
        var domain = Generate("Sales.Domain", Prelude + "[assembly: ApplicationDomain(\"Sales\")]");
        var host = Generate("Sales.Host", Host, api, Reference(domain), Reference(orders));
        var catalog = GeneratorTestHarness.RunCatalog("Sales.Catalog", [api], [Export(domain), Export(orders)]);
        foreach (var run in new[] { host, catalog })
        {
            Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1002" &&
                d.GetMessage().Contains("Missing implementation of 'Sales.Query.Count'"));
            AssertDeterministic(run);
        }
    }

    [Theory]
    [InlineData("Orders", "Multiple implementations")]
    [InlineData("ConflictingRoute", "Duplicate public HTTP route")]
    [InlineData("ConflictingId", "Multiple implementations")]
    public void Generate_WhenTwoRolesConflict_ShouldRejectTheCompleteInventory(string kind, string message)
    {
        var api = Reference(GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract));
        var orders = Generate("Sales.Orders", RolePrelude + Orders, api);
        var other = kind == "Orders" ? Orders : """
            internal sealed class QueryHandlerInspect : QueryHandler
            {
                [PublicHttp(ApiHttpMethod.Post, "SALES/{key}")]
                public Task<Result> InspectAsync(int key) => throw new NotImplementedException();
            }
            """;
        if (kind == "ConflictingId")
            other = other.Replace("[PublicHttp", "[Operation(Id = \"sales.query.published\"), PublicHttp")
                .Replace("SALES/", "other/");
        var reports = Generate("Sales.Reporting", RolePrelude.Replace("sales.orders", "sales.reporting") + Reporting + other, api);
        var domain = Generate("Sales.Domain", Prelude + "[assembly: ApplicationDomain(\"Sales\")]");
        var host = Generate("Sales.Host", Host, api, Reference(domain), Reference(orders), Reference(reports));
        Assert.Contains(host.DriverDiagnostics, d => d.Id == "MO1002" && d.GetMessage().Contains(message));
    }

    [Fact]
    public void Generate_WhenProtocolSignatureChangesUnderPinnedId_ShouldRejectStaleRoleMetadata()
    {
        var api = Reference(GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract));
        var orders = Generate("Sales.Orders", RolePrelude + Orders + Reporting, api);
        var domain = Generate("Sales.Domain", Prelude + "[assembly: ApplicationDomain(\"Sales\")]");
        var revised = Reference(GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract.Replace("int id", "long id")));
        var catalog = GeneratorTestHarness.RunCatalog("Sales.Catalog", [revised], [Export(orders), Export(domain)]);
        Assert.Contains(catalog.DriverDiagnostics, d => d.Id == "MO1002" && d.GetMessage().Contains("Sales.Query.Published"));
    }

    [Theory]
    [InlineData("Task<Result> Act<T>();")]
    [InlineData("Task<Result> ActAsync<T>();")]
    [InlineData("Task<Result> ActAsync(ref int id);")]
    [InlineData("Task<Result> ActAsync(params int[] keys);")]
    [InlineData("Task<Result> ActAsync(CancellationToken ct, Input dto);")]
    [InlineData("Task<Result> ActAsync(System.IO.Stream file);")]
    [InlineData("Task<Result> ActAsync(IServiceProvider services);")]
    [InlineData("Task<Result<System.IO.Stream>> ActAsync();")]
    [InlineData("Task<int> ActAsync();")]
    [InlineData("Task<Result?> ActAsync();")]
    [InlineData("Task<Result>? ActAsync();")]
    [InlineData("Task<Result> ActAsync(IDisposable dependency);")]
    [InlineData("Task<Result> ActAsync(); Task<Result> ActAsync(Input input);")]
    [InlineData("[CommandOperation] Task<Result> ActAsync();")]
    [InlineData("[PublicHttp(ApiHttpMethod.Post, \"actions\")] Task<Result> ActAsync();")]
    [InlineData("[Operation(Id = \"../invalid\")] Task<Result> ActAsync();")]
    [InlineData("Task<Result> ActAsync() => throw new NotImplementedException();")]
    public void Generate_WhenContractSignatureIsInvalid_ShouldIdentifyDeclaration(string declaration)
    {
        var run = GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + $$"""
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface ISalesQueryApi { {{declaration}} }
            public record Input(string Name);
            """);
        AssertInvalid(run);
    }

    [Theory]
    [InlineData("[OpenApi]", "")]
    [InlineData("[CustomPolicy]", "")]
    [InlineData("", "[AllowAnonymous]")]
    [InlineData("", "[Authorize]")]
    [InlineData("", "[RequirePermission(\"Sales.Read\")]")]
    [InlineData("", "[Requirements]")]
    [InlineData("", "[ExecutionTransaction(ExecutionTransactionMode.Inherit)]")]
    public void Generate_WhenContractDeclaresServerPolicy_ShouldReportThePolicyOwner(string api, string method)
    {
        var run = GeneratorTestHarness.Run(Prelude + $$"""
            using Microsoft.AspNetCore.Authorization;
            using Monica.Core.Authorization;
            public sealed class OpenApiAttribute : Attribute, IAllowAnonymous;
            [AttributeUsage(AttributeTargets.Interface)]
            public sealed class CustomPolicyAttribute : AuthorizeAttribute;
            public sealed class RequirementsAttribute : Attribute, IAuthorizationRequirementData
            {
                public System.Collections.Generic.IEnumerable<IAuthorizationRequirement> GetRequirements() => [];
            }
            {{api}}
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface ISalesQueryApi
            {
                {{method}}
                Task<Result> ReadAsync();
                Task<Result> ListAsync();
            }
            """, new OperationSourceGenerator());
        Assert.Empty(run.OutputErrors);
        var error = Assert.Single(run.DriverDiagnostics, d => d.Id == "MO1001");
        Assert.Contains("handler", error.GetMessage());
        Assert.Equal(api.Length == 0 ? "ReadAsync" : "ISalesQueryApi",
            error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        AssertDeterministic(run);
    }

    [Fact]
    public void Generate_WhenReferencedContractAllowsAnonymous_ShouldRejectTheBinding()
    {
        var api = GeneratorTestHarness.CompileToMetadataReference("Sales.Protocol", Prelude + """
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface ISalesQueryApi
            {
                [Microsoft.AspNetCore.Authorization.AllowAnonymous]
                Task<Result<int>> CountAsync();
            }
            """, TestContext.Current.CancellationToken);
        var role = Generate("Sales.Role", RolePrelude + Reporting.Replace("public Task",
            "[Monica.Core.Authorization.RequirePermission(\"Sales.Read\")] public Task"), api);
        Assert.Contains(role.DriverDiagnostics, d => d.Id == "MO1001" && d.Location.IsInSource &&
            d.GetMessage().Contains("AllowAnonymousAttribute"));
    }

    [Fact]
    public void Generate_WhenPolicyIsOnTheHandler_ShouldAllowContractRoutingAndLocalOnly()
    {
        var run = GeneratorTestHarness.Run(RolePrelude + """
            public sealed class ProxyInvokeAttribute : Attribute;
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface ISalesQueryApi
            {
                [ProxyInvoke, LocalOnly, Operation(Id = "Sales.Query.Pinned", Placement = OperationPlacement.ActiveOwner)]
                Task<Result<int>> CountAsync();
            }
            internal sealed class QueryHandlerCount : QueryHandler<ISalesQueryApi>
            {
                [Monica.Core.Authorization.RequirePermission("Sales.Read"), ExecutionTransaction(ExecutionTransactionMode.Inherit)]
                public Task<Result<int>> CountAsync() => Task.FromResult(Result.Success(0));
            }
            """, new OperationSourceGenerator());
        _ = Reference(run);
        Assert.Contains("Sales.Query.Pinned", run.GeneratedSources["ApplicationOperations.g.cs"]);
    }

    [Fact]
    public void Generate_WhenTwoApisClaimTheSameIntent_ShouldIdentifyBothAsOneDomainBoundary()
    {
        var run = GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract + """
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface IAlternateQueryApi { Task<Result> InspectAsync(); }
            """);
        AssertInvalid(run);
    }

    [Theory]
    [InlineData("QueryHandler<ISalesCommandApi>", "Task<Result> SubmitAsync(CancellationToken ct)")]
    [InlineData("QueryHandler<Input>", "Task<Result> ReadAsync()")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result> MissingAsync()")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(int other, Input input, CancellationToken ct)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(Input input, int id, CancellationToken ct)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(long id, Input input, CancellationToken ct)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(int id, Input? input, CancellationToken ct)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string?>> ReadAsync(int id, Input input, CancellationToken ct)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(int id, Input input)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<string>> ReadAsync(int id, Input input, CancellationToken cancellationToken)")]
    [InlineData("QueryHandler<ISalesQueryApi>", "Task<Result<int>> ReadAsync(int id, Input input, CancellationToken ct)")]
    [InlineData("ISalesCommandApi", "Task<Result> SubmitAsync(CancellationToken ct)")]
    public void Generate_WhenHandlerDoesNotMatchOneApiMethod_ShouldRejectTheHandler(string marker, string signature)
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + Contract + $$"""
            internal sealed class Invalid : {{marker}}
            {
                public {{signature}} => throw new NotImplementedException();
            }
            """);
        AssertInvalid(run);
    }

    [Fact]
    public void Generate_WhenHandlerAndApiDomainsDiffer_ShouldRejectTheHandler()
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude.Replace("\"Sales\"", "\"Billing\"") + Contract + Orders);
        AssertInvalid(run);
    }

    [Theory]
    [InlineData("QueryHandler<ISalesQueryApi>", "[PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("QueryHandler<ISalesQueryApi>", "[Operation(Id = \"Other\")]")]
    [InlineData("QueryHandler<ISalesQueryApi>", "[LocalOnly]")]
    [InlineData("QueryHandler", "")]
    [InlineData("QueryHandler", "[QueryOperation, PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("ResourceService", "")]
    [InlineData("ResourceService", "[QueryOperation]")]
    [InlineData("ResourceService", "[PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("ResourceService", "[CommandOperation, QueryOperation, PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("ResourceService", "[QueryOperation, Operation(Id = \"wrong\"), PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("ApplicationService", "[PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    [InlineData("object", "[PublicHttp(ApiHttpMethod.Get, \"count\")]")]
    public void Generate_WhenImplementationMetadataIsMisplaced_ShouldRejectTheMethod(string marker, string attributes)
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + Contract + $$"""
            internal sealed class Invalid : {{marker}}
            {
                {{attributes}}
                public Task<Result<int>> CountAsync() => throw new NotImplementedException();
            }
            """);
        AssertInvalid(run);
    }

    [Fact]
    public void Generate_WhenHandlerHasMoreThanOnePublicMethod_ShouldRequireNonPublicHelpers()
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + Contract +
            Reporting.Replace("public Task", "public int Helper() => 1; public Task"));
        AssertInvalid(run);
    }

    [Theory]
    [InlineData("PublicHttp(ApiHttpMethod.Post, \"sales\")", "int id")]
    [InlineData("PublicHttp(ApiHttpMethod.Put, \"sales\", Binding = ApiRequestBinding.Body)", "int id")]
    [InlineData("PublicHttp(ApiHttpMethod.Post, \"sales/{id}\")", "Input input")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales/{id}\")", "Input id")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales/{id}/{Id}\")", "int id")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales/{id}.json\")", "int id")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales/{**path}/suffix\")", "string path")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales\")", "Input input, int id")]
    [InlineData("PublicHttp(ApiHttpMethod.Delete, \"sales\")", "Input first, Input second")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales\")", "int[] keys")]
    [InlineData("PublicHttp(ApiHttpMethod.Post, \"sales\", Binding = ApiRequestBinding.Form)", "Input input")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"one\"), PublicHttp(ApiHttpMethod.Get, \"two\")", "")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales\")", "Uri location")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"sales\")", "TimeSpan duration")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"_monica/internal/v1/read\")", "")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"\")", "")]
    [InlineData("PublicHttp(ApiHttpMethod.Get, \"../read\")", "")]
    public void Generate_WhenTransportIsAmbiguous_ShouldIdentifyDeclaration(string exposure, string parameters)
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + $$"""
            [ApplicationContract("Sales", OperationIntent.Query)]
            public interface ISalesQueryApi { Task<Result> ReadAsync({{parameters}}); }
            public record Input(int Id);
            internal sealed class QueryHandlerRead : QueryHandler<ISalesQueryApi>
            {
                [{{exposure}}]
                public Task<Result> ReadAsync({{parameters}}) => throw new NotImplementedException();
            }
            """);
        AssertInvalid(run);
    }

    [Theory]
    [InlineData("CommandOperation")]
    [InlineData("QueryOperation, ExecutionTransaction(ExecutionTransactionMode.Automatic)")]
    public void Generate_WhenStreamingWithTransaction_ShouldRejectAtBuildTime(string attributes)
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + $$"""
            internal sealed class ResourceOrder : ResourceService
            {
                [{{attributes}}, PublicHttp(ApiHttpMethod.Get, "items")]
                public System.Collections.Generic.IAsyncEnumerable<int> ReadAsync() => throw new NotImplementedException();
            }
            """);
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001" && d.GetMessage().Contains("transaction"));
    }

    [Theory]
    [InlineData("QueryOperation", true)]
    [InlineData("CommandOperation, ExecutionTransaction(ExecutionTransactionMode.Inherit)", false)]
    public void Generate_WhenStreamingAnOverride_ShouldUseTheEffectiveTransactionMode(string attributes, bool rejected)
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + $$"""
            internal abstract class BaseOrders : ResourceService
            {
                [ExecutionTransaction(ExecutionTransactionMode.Automatic)]
                public abstract System.Collections.Generic.IAsyncEnumerable<int> ReadAsync();
            }
            internal sealed class ResourceOrder : BaseOrders
            {
                [{{attributes}}, PublicHttp(ApiHttpMethod.Get, "items")]
                public override System.Collections.Generic.IAsyncEnumerable<int> ReadAsync() => throw new NotImplementedException();
            }
            """);
        if (rejected)
            Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001" && d.GetMessage().Contains("transaction"));
        else
            _ = Reference(run);
    }

    [Fact]
    public void Generate_WhenHttpOperationHasNoResponseProjection_ShouldFailAtBuildTime()
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + """
            internal sealed class ResourceOrder : ResourceService
            {
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "count")]
                public Task<int> CountAsync() => Task.FromResult(0);
            }
            """);
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001");
    }

    [Fact]
    public async Task Analyze_WhenImplementationsBypassThePipeline_ShouldRejectActivationResolutionCallsAndMethodGroups()
    {
        var run = GeneratorTestHarness.RunRole("Sales.Role", RolePrelude + Contract + Orders + Reporting + """
            internal sealed class ResourceOrder : ResourceService
            {
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "sales/items")]
                public Task<Result> ListAsync() => throw new NotImplementedException();
            }
            internal sealed class Bypass(QueryHandlerCount count, ResourceOrder resource)
            {
                public Task<Result<int>> ReadAsync() => count.CountAsync();
                public Task<Result<int>> ActivateAsync() => new QueryHandlerCount().CountAsync();
                public Task<Result> ResourceAsync() => resource.ListAsync();
                public Func<Task<Result>> Capture() => resource.ListAsync;
                public object Resolve() => GetRequiredKeyedService<CommandHandlerSubmit>();
                public object ResolveType() => GetService(typeof(QueryHandlerRead));
                private static object GetRequiredKeyedService<T>() => throw new NotImplementedException();
                private static object GetService(Type type) => throw new NotImplementedException();
            }
            internal sealed class Caller(ISalesQueryApi api)
            {
                public Task<Result<int>> ReadAsync() => api.CountAsync();
            }
            """);
        _ = Reference(run);
        var diagnostics = await run.OutputCompilation.WithAnalyzers([new OperationBoundaryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(9, diagnostics.Count(d => d.Id == "MO1003"));
    }

    private static GeneratorTestHarness.GeneratorTestRun Generate(string name, string source, params MetadataReference[] references) =>
        GeneratorTestHarness.RunNamedWithReferences(name, source, references, new OperationSourceGenerator());

    private static string Export(GeneratorTestHarness.GeneratorTestRun run)
    {
        Assert.Empty(run.DriverDiagnostics);
        Assert.Empty(run.OutputErrors);
        return (string)run.OutputCompilation.Assembly.GetAttributes().Single(a =>
            a.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyMetadataAttribute" &&
            a.ConstructorArguments[0].Value as string == "Monica.ApplicationModel.Export.v4").ConstructorArguments[1].Value!;
    }

    private static void AssertInvalid(GeneratorTestHarness.GeneratorTestRun run)
    {
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001" && d.Location.IsInSource);
        AssertDeterministic(run);
    }

    private static void AssertDeterministic(GeneratorTestHarness.GeneratorTestRun run)
    {
        var again = run.RunAgain();
        Assert.Equal(run.GeneratedSources.OrderBy(p => p.Key), again.GeneratedSources.OrderBy(p => p.Key));
        Assert.Equal(run.DriverDiagnostics.Select(d => d.ToString()), again.DriverDiagnostics.Select(d => d.ToString()));
    }

    private static MetadataReference Reference(GeneratorTestHarness.GeneratorTestRun run)
    {
        Assert.Empty(run.DriverDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(run.OutputErrors);
        using var output = new MemoryStream();
        var result = run.OutputCompilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(output.ToArray());
    }
}
