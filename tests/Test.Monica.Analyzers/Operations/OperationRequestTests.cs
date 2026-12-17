using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Monica.ApplicationModel.Models;
using Monica.Core.JsonSerialization.Models;
using Xunit;

namespace Test.Monica.Generators.Operations;

public sealed class OperationRequestTests
{
    private static readonly Lazy<OperationCatalog> Catalog = new(CompileProtocol);

    private static OperationCatalog CompileProtocol()
    {
        var run = GeneratorTestHarness.RunProtocol("Requests.Protocol", """
            using System;
            using System.Text.Json.Serialization;
            using System.Threading;
            using System.Threading.Tasks;
            using Monica.ApplicationModel.Annotations;
            using Monica.Core.Results;

            [ApplicationContract("Sales", "sales.orders")]
            public interface IContractOrder
            {
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "orders/{Id:guid?}")]
                Task<Result> FindAsync(Guid? id, string filter);
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "lang/{culture=en-US}")]
                Task<Result> LanguageAsync(string? culture);
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "files/{*path}")]
                Task<Result> FileAsync(string path);
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "files/{**path}")]
                Task<Result> TreeAsync(string path);
                [QueryOperation, PublicHttp(ApiHttpMethod.Get, "events/{when}")]
                Task<Result> EventsAsync(DateTime when, Query query, CancellationToken ct = default);
                [CommandOperation, PublicHttp(ApiHttpMethod.Put, "orders/{id:guid}")]
                Task<Result> UpdateAsync(Input input, Guid id);
                [CommandOperation, PublicHttp(ApiHttpMethod.Post, "items")]
                Task<Result> AddAsync(int[] items);
                [QueryOperation, PublicHttp(ApiHttpMethod.Post, "report", Binding = ApiRequestBinding.Query)]
                Task<Result> ReportAsync(string? name, int page = 1);
            }

            public record Input(Guid Id);
            public record Query([property: JsonPropertyName("when[]")] DateTime[] Samples,
                DateTimeOffset Instant, DayOfWeek Day, DateTime? Missing, [property: JsonIgnore] string Hidden);
            """);
        Assert.Empty(run.DriverDiagnostics);
        using var stream = new MemoryStream();
        var emitted = run.OutputCompilation.Emit(stream);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return OperationCatalog.FromAssemblies([Assembly.Load(stream.ToArray())]);
    }

    private static ApplicationOperationDefinition Operation(string method) =>
        Catalog.Value.Operations.Single(op => op.MethodName == method);

    private static OperationRequestWriter Request(string method, params object?[] args)
    {
        var writer = new OperationRequestWriter(DateTimeWireFormat.Iso8601WallClock, JsonSerializerOptions.Web);
        Operation(method).HttpBinding!.WriteRequest!(writer, args);
        return writer;
    }

    [Fact]
    public void GeneratedRequest_ShouldResolveConstrainedOptionalAndDefaultSegments()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"orders/{id}?filter=open", Request("FindAsync", id, "open").ToString());
        Assert.Equal("orders?filter=a%2Bb%20%26%20x", Request("FindAsync", null, "a+b & x").ToString());
        Assert.Equal("lang/en-US", Request("LanguageAsync", (object?)null).ToString());
        Assert.Equal("report?page=2", Request("ReportAsync", null, 2).ToString());
    }

    [Fact]
    public void GeneratedRequest_ShouldDistinguishCatchAllSeparators()
    {
        const string value = "folder A/child?#";
        Assert.Equal("files/folder%20A%2Fchild%3F%23", Request("FileAsync", value).ToString());
        Assert.Equal("files/folder%20A/child%3F%23", Request("TreeAsync", value).ToString());
        Assert.Throws<InvalidOperationException>(() => Request("TreeAsync", "../secret"));
    }

    [Fact]
    public void GeneratedRequest_ShouldKeepTheOriginalJsonValueIndependentOfTheRoute()
    {
        var op = Operation("UpdateAsync");
        var body = Activator.CreateInstance(op.ContractMethod!.GetParameters()[0].ParameterType, Guid.NewGuid());
        var id = Guid.NewGuid();
        var request = Request("UpdateAsync", body, id);
        Assert.Equal($"orders/{id}", request.ToString());
        Assert.Same(body, request.Body);
        Assert.Equal([OperationParameterSource.Body, OperationParameterSource.Route], op.HttpBinding!.ParameterSources);
        Assert.Throws<InvalidOperationException>(() => Request("UpdateAsync", body, null));
        int[] items = [1, 2];
        Assert.Same(items, Request("AddAsync", items).Body);
    }

    [Theory]
    [InlineData("T")]
    [InlineData(" ")]
    public void GeneratedRequest_ShouldUseHostDateFormatAliasesAndRepeatedKeys(string separator)
    {
        var format = separator == "T" ? DateTimeWireFormat.Iso8601WallClock : DateTimeWireFormat.SpaceSeparatedWallClock;
        var op = Operation("EventsAsync");
        var when = new DateTime(2026, 7, 28, 14, 30, 0).AddTicks(1_234_567);
        var dto = Activator.CreateInstance(op.ContractMethod!.GetParameters()[1].ParameterType,
            new[] { DateTime.SpecifyKind(when, DateTimeKind.Utc), DateTime.SpecifyKind(when.AddTicks(1), DateTimeKind.Local) },
            new DateTimeOffset(when, TimeSpan.FromHours(8)), DayOfWeek.Friday, null, "ignored");
        var writer = new OperationRequestWriter(format, JsonSerializerOptions.Web);
        op.HttpBinding!.WriteRequest!(writer, [when, dto]);
        var prefix = $"2026-07-28{separator}14:30:00.123456";
        Assert.StartsWith($"events/{Uri.EscapeDataString(prefix + "7")}?", writer.ToString());
        var query = QueryHelpers.ParseQuery(new Uri($"https://localhost/{writer}").Query);
        Assert.Equal(new[] { prefix + "7", prefix + "8" }, query["when[]"].Select(value => value!));
        Assert.Equal("2026-07-28T14:30:00.1234567+08:00", query["instant"].ToString());
        Assert.Equal("Friday", query["day"].ToString());
        Assert.Equal(3, query.Count);
    }
}
