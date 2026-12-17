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
        using Monica.Core.Results;

        """;

    private const string Contract = """
        [ApplicationContract("Sales", "sales.orders")]
        public interface IContractOrder
        {
            [QueryOperation, PublicHttp(ApiHttpMethod.Post, "sales/{id}")]
            Task<Result<string>> ReadAsync(int id, Input input, CancellationToken ct = default);
            [CommandOperation, InternalOperation]
            Task<Result> SubmitAsync(CancellationToken ct = default);
            [QueryOperation, LocalOnly]
            Task<Result<int>> CountAsync();
        }
        public sealed record Input(string Name);
        """;

    private const string Role = """
        [assembly: ApplicationRole("sales.orders", "Sales")]
        internal sealed class OperationOrder : IContractOrder
        {
            public Task<Result<string>> ReadAsync(int id, Input input, CancellationToken ct) => Task.FromResult(Result.Success(input.Name));
            public Task<Result> SubmitAsync(CancellationToken ct) => Task.FromResult(Result.Success());
            public Task<Result<int>> CountAsync() => Task.FromResult(Result.Success(0));
        }
        """;

    [Fact]
    public void Generate_WhenSplitAcrossAssemblies_ShouldKeepRoleTypesOutOfProtocolAndJoinHost()
    {
        var protocol = GeneratorTestHarness.RunProtocol("Sales.Protocol", Prelude + Contract);
        var contractReference = Reference(protocol);
        var clients = protocol.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("IApplicationClient<", clients);
        Assert.Contains("WithTransaction", clients);
        Assert.DoesNotContain("OperationOrder", clients);
        Assert.Contains("_monica/internal/v1/Sales.IContractOrder.SubmitAsync", clients);
        var role = GeneratorTestHarness.RunNamedWithReferences("Sales.Orders", Prelude + Role,
            [contractReference], new OperationSourceGenerator());
        var roleReference = Reference(role);
        var source = role.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("record struct Args", source);
        Assert.Contains("OperationExecutionBinding<", source);
        Assert.DoesNotContain("IApplicationClient<", source);

        var domain = GeneratorTestHarness.RunNamedWithReferences("Sales.Domain",
            Prelude + "[assembly: ApplicationDomain(\"Sales\")]", [], new OperationSourceGenerator());
        var host = GeneratorTestHarness.RunNamedWithReferences("Sales.Host", Prelude + """
            [assembly: ApplicationHost]
            public sealed class Consumer(IContractOrder orders)
            {
                public Task<Result<int>> CountAsync() => orders.CountAsync();
            }
            """, [contractReference, roleReference, Reference(domain)], new OperationSourceGenerator());
        _ = Reference(host);
        var output = string.Join("\n", host.GeneratedSources.Values);
        Assert.Contains("GeneratedApplicationManifest", output);
        Assert.Contains("Operations_Sales_Protocol", output);
        Assert.Contains("Operations_Sales_Orders", output);
        Assert.Contains("Sales.IContractOrder.CountAsync", output);
        Assert.Equal(host.GeneratedSources.OrderBy(p => p.Key), host.RunAgain().GeneratedSources.OrderBy(p => p.Key));
    }

    [Theory]
    [InlineData("Task<Result> ActAsync<T>();")]
    [InlineData("Task<Result> ActAsync(ref int id);")]
    [InlineData("Task<Result> ActAsync(params int[] keys);")]
    [InlineData("Task<Result> ActAsync(CancellationToken ct, Input dto);")]
    [InlineData("Task<Result> ActAsync(Input first, Input second);")]
    [InlineData("Task<Result> ActAsync(System.IO.Stream file);")]
    [InlineData("Task<Result> ActAsync(IServiceProvider services);")]
    [InlineData("Task<Result<System.IO.Stream>> ActAsync();")]
    [InlineData("Task<int> ActAsync();")]
    [InlineData("Task<Result?> ActAsync();")]
    [InlineData("Task<Result>? ActAsync();")]
    [InlineData("Task<Result> ActAsync(IDisposable dependency);")]
    [InlineData("Task<Result> ActAsync(); [QueryOperation, LocalOnly] Task<Result> ActAsync(Input input);")]
    [InlineData("[CommandOperation] Task<Result> ActAsync();")]
    [InlineData("[InternalOperation] Task<Result> ActAsync();")]
    public void Generate_WhenContractSignatureIsInvalid_ShouldIdentifyDeclaration(string declaration)
    {
        var run = GeneratorTestHarness.Run(Prelude + $$"""
            [ApplicationContract("Sales", "sales.orders")]
            public interface IContractOrder { [QueryOperation, LocalOnly] {{declaration}} }
            public record Input(string Name);
            """, new OperationSourceGenerator());
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001" && d.Location.IsInSource);
    }

    [Theory]
    [InlineData("sales.other")]
    [InlineData("sales.operations")]
    public void Generate_WhenRoleDiffersFromContract_ShouldRejectWrongOwner(string role)
    {
        var run = GeneratorTestHarness.Run([Prelude + Contract, Prelude + Role.Replace("sales.orders", role)],
            new OperationSourceGenerator());
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001" && d.GetMessage().Contains("different application role"));
    }

    [Fact]
    public void Generate_WhenScalarAndDtoBothOwnRouteKey_ShouldFail()
    {
        var run = GeneratorTestHarness.Run(Prelude + Contract.Replace("Input(string Name)", "Input(int Id)"),
            new OperationSourceGenerator());
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001");
    }

    [Fact]
    public void Generate_WhenHttpOperationHasNoResponseProjection_ShouldFailAtBuildTime()
    {
        var run = GeneratorTestHarness.Run(Prelude + """
            [assembly: ApplicationRole("sales.orders", "Sales")]
            [OperationGroup("orders")]
            internal sealed class OperationOrder
            {
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "count")]
                public Task<int> CountAsync() => Task.FromResult(0);
            }
            """, new OperationSourceGenerator());
        Assert.Contains(run.DriverDiagnostics, d => d.Id == "MO1001");
    }

    [Fact]
    public async Task Analyze_WhenImplementationIsCalledOrInjected_ShouldRejectPipelineBypass()
    {
        var run = GeneratorTestHarness.RunProtocol("Sales.Tests", Prelude + Role + Contract + """
            internal sealed class Bypass(OperationOrder order)
            {
                public Task<Result<int>> ReadAsync() => order.CountAsync();
                public Task<Result<int>> ActivateAsync() => new OperationOrder().CountAsync();
            }
            """);
        Assert.Empty(run.OutputErrors);
        var diagnostics = await run.OutputCompilation.WithAnalyzers([new OperationBoundaryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, diagnostics.Count(d => d.Id == "MO1003"));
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
