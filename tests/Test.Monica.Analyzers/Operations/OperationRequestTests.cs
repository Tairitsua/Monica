using System.Reflection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Xunit;

namespace Test.Monica.Generators.Operations;

public sealed class OperationRequestTests
{
    private static readonly Lazy<OperationCatalog> Catalog = new(CompileOperations);

    private static OperationCatalog CompileOperations()
    {
        var run = GeneratorTestHarness.RunRole("Requests.Role", """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Monica.Application.Abstractions;
            using Monica.ApplicationModel.Annotations;
            using Monica.Core.Execution;
            using Monica.Core.Results;

            [assembly: ApplicationRole("sales.orders", "Sales")]

            [ApplicationContract("Sales", OperationIntent.Query, Placement = OperationPlacement.ActiveOwner)]
            public interface ISalesQueryApi
            {
                Task<Result> FindAsync(Guid? id, string filter, CancellationToken ct = default);
                Task<Result> MatchAsync(Input first, int page, Input second);
                [LocalOnly] Task<Result> CheckAsync(Input first, Input second);
                Task<Result> RefreshAsync();
            }

            public record Input(Guid Id);

            internal sealed class QueryHandlerFind : QueryHandler<ISalesQueryApi>
            {
                [PublicHttp(ApiHttpMethod.Get, "orders/{Id:guid?}")]
                public Task<Result> FindAsync(Guid? id, string filter, CancellationToken ct) => throw new NotImplementedException();
            }
            internal sealed class QueryHandlerMatch : QueryHandler<ISalesQueryApi>
            {
                public Task<Result> MatchAsync(Input first, int page, Input second) => throw new NotImplementedException();
            }
            internal sealed class QueryHandlerCheck : QueryHandler<ISalesQueryApi>
            {
                public Task<Result> CheckAsync(Input first, Input second) => throw new NotImplementedException();
            }
            internal sealed class QueryHandlerRefresh : QueryHandler<ISalesQueryApi>
            {
                public Task<Result> RefreshAsync() => throw new NotImplementedException();
            }
            internal sealed class CommandHandlerReplace : CommandHandler
            {
                [Operation(Id = "Sales.Command.Original")]
                [PublicHttp(ApiHttpMethod.Put, "orders/{id:guid}")]
                public Task<Result> ReplaceAsync(Input input, Guid id) => throw new NotImplementedException();
            }

            internal sealed class ResourceOrder : ResourceService
            {
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "lang/{culture=en-US}")]
                public Task<Result> LanguageAsync(string? culture) => throw new NotImplementedException();
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "files/{*path}")]
                public Task<Result> FileAsync(string path) => throw new NotImplementedException();
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "tree/{**path}")]
                public Task<Result> TreeAsync(string path) => throw new NotImplementedException();
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "events/{when}")]
                public Task<Result> EventsAsync(DateTime when, Input query, CancellationToken ct = default) => throw new NotImplementedException();
                [CommandOperation, PublicHttp(ApiHttpMethod.Post, "items")]
                public Task<Result> AddAsync(int[] items) => throw new NotImplementedException();
                [QueryOperation(Id = "Sales.Query.Summary"), PublicHttp(ApiHttpMethod.Post, "report", Binding = ApiRequestBinding.Query)]
                public Task<Result> ReportAsync(string? name, int page = 1) => throw new NotImplementedException();
            }
            """);
        Assert.Empty(run.DriverDiagnostics);
        Assert.Empty(run.OutputErrors);
        using var stream = new MemoryStream();
        var emitted = run.OutputCompilation.Emit(stream);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return OperationCatalog.FromAssemblies([Assembly.Load(stream.ToArray())]);
    }

    private static ApplicationOperationDefinition Operation(string method) =>
        Catalog.Value.Operations.Single(op => op.MethodName == method);

    [Fact]
    public void Generate_WhenTypedHandlerIsPublic_ShouldUseIndependentRestAndRpcBindings()
    {
        var operation = Operation("FindAsync");
        Assert.Equal("Sales.Query.Find", operation.OperationId);
        Assert.Equal("sales.orders", operation.RoleId);
        Assert.Equal(OperationPlacement.ActiveOwner, operation.Placement);
        Assert.Equal("ISalesQueryApi", operation.ContractMethod!.DeclaringType!.Name);
        Assert.Equal("QueryHandlerFind", operation.Binding!.ImplementationType.Name);
        var http = operation.PublicHttpBinding!;
        Assert.Equal("GET", http.Method);
        Assert.Equal("orders/{Id:guid?}", http.Route);
        Assert.Equal([OperationParameterSource.Route, OperationParameterSource.Query], http.ParameterSources);
        var rpc = operation.InternalRpcBinding!;
        Assert.Equal("POST", rpc.Method);
        Assert.Equal("_monica/internal/v1/Sales.Query.Find", rpc.Route);
        Assert.Equal(ApiRequestBinding.Body, rpc.Binding);
        Assert.Equal([OperationParameterSource.RpcArgument, OperationParameterSource.RpcArgument], rpc.ParameterSources);
        Assert.NotEqual(http.TransportBindingId, rpc.TransportBindingId);
    }

    [Fact]
    public async Task InvokeAsync_WhenContractHasCancellation_ShouldPreserveArgumentOrderAndPassCancellationSeparately()
    {
        var client = Assert.Single(Catalog.Value.ApiClients);
        var invoker = new RecordingInvoker();
        var proxy = Activator.CreateInstance(client.ImplementationType, invoker);
        var id = Guid.NewGuid();
        var token = TestContext.Current.CancellationToken;
        var call = Operation("FindAsync").ContractMethod!.Invoke(proxy, [id, "open", token]);
        await Assert.IsAssignableFrom<Task<Result>>(call);
        Assert.Equal("Sales.Query.Find", invoker.Id);
        Assert.Equal<object?[]>([id, "open"], invoker.Arguments);
        Assert.Equal(token, invoker.Cancellation);
    }

    [Fact]
    public void Generate_WhenRestIsAbsent_ShouldSupportMultipleInputsAndRespectLocalOnly()
    {
        var match = Operation("MatchAsync");
        Assert.Null(match.PublicHttpBinding);
        Assert.Equal(Enumerable.Repeat(OperationParameterSource.RpcArgument, 3), match.InternalRpcBinding!.ParameterSources);
        Assert.Empty(Operation("RefreshAsync").InternalRpcBinding!.ParameterSources);
        var check = Operation("CheckAsync");
        Assert.NotNull(check.Binding);
        Assert.Null(check.InternalRpcBinding);
        Assert.Null(check.PublicHttpBinding);
    }

    [Fact]
    public void Generate_WhenOnlyHttpIsDeclared_ShouldKeepImplementationIdsAndRestSources()
    {
        var replace = Operation("ReplaceAsync");
        Assert.Equal("Sales.Command.Original", replace.OperationId);
        Assert.Equal(OperationIntent.Command, replace.Intent);
        Assert.Null(replace.ContractMethod);
        Assert.Null(replace.InternalRpcBinding);
        Assert.Equal([OperationParameterSource.Body, OperationParameterSource.Route], replace.PublicHttpBinding!.ParameterSources);
        var events = Operation("EventsAsync");
        Assert.Equal("Sales.Query.Order.Events", events.OperationId);
        Assert.Null(events.ContractMethod);
        Assert.Null(events.InternalRpcBinding);
        Assert.Equal([OperationParameterSource.Route, OperationParameterSource.QueryObject], events.PublicHttpBinding!.ParameterSources);
        Assert.Equal("lang/{culture=en-US}", Operation("LanguageAsync").PublicHttpBinding!.Route);
        Assert.Equal("files/{*path}", Operation("FileAsync").PublicHttpBinding!.Route);
        Assert.Equal("tree/{**path}", Operation("TreeAsync").PublicHttpBinding!.Route);
        Assert.Equal("Sales.Command.Order.Add", Operation("AddAsync").OperationId);
        Assert.Equal([OperationParameterSource.Body], Operation("AddAsync").PublicHttpBinding!.ParameterSources);
        Assert.Equal("Sales.Query.Summary", Operation("ReportAsync").OperationId);
        Assert.Equal([OperationParameterSource.Query, OperationParameterSource.Query], Operation("ReportAsync").PublicHttpBinding!.ParameterSources);
    }

    private sealed class RecordingInvoker : IApplicationApiInvoker
    {
        public string? Id { get; private set; }
        public object?[] Arguments { get; private set; } = [];
        public CancellationToken Cancellation { get; private set; }

        public Task<TResult> InvokeAsync<TResult>(string operationId, object?[] arguments,
            CancellationToken cancellationToken = default, ApiTransaction transaction = ApiTransaction.Shared)
            where TResult : class, IRemoteResultEnvelope<TResult>
        {
            Id = operationId;
            Arguments = arguments;
            Cancellation = cancellationToken;
            return Task.FromResult(Assert.IsAssignableFrom<TResult>(Result.Success()));
        }
    }
}
