using System.Text.Json;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.Authorization;
using Monica.Core.Execution;
using Monica.Core.Results;
using Xunit;

namespace Test.Monica.Generators.Operations;

public sealed class OperationManifestTests
{
    [Fact]
    public void Serialize_ShouldDescribeLocalArgumentsAndOrderPoliciesWithEqualNames()
    {
        using var document = JsonDocument.Parse(OperationManifest.Serialize(new Manifest()));
        var root = document.RootElement;
        Assert.Equal(3, root.GetProperty("schemaVersion").GetInt32());
        var operation = Assert.Single(root.GetProperty("operations").EnumerateArray());
        Assert.Equal("Inherit", operation.GetProperty("transaction").GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("publicHttpBinding").ValueKind);
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("internalRpcBinding").ValueKind);
        Assert.Equal(["System.Int32", "System.Threading.CancellationToken"], operation.GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("type").GetString()));
        var policies = operation.GetProperty("authorization").GetProperty("policies").EnumerateArray();
        Assert.Equal(["a/r1/x", "a/r1/y", "a/r2/x", "b/r1/x"], policies.Select(p =>
            $"{p.GetProperty("permission")}/{p.GetProperty("roles")}/{p.GetProperty("authenticationSchemes")}"));
    }

    private interface IQuery
    {
        [LocalOnly]
        Task<Result> ReadAsync(int page, CancellationToken cancellationToken);
    }

    private sealed class Reader
    {
        [RequirePermission("b", Policy = "same", Roles = "r1", AuthenticationSchemes = "x")]
        [RequirePermission("a", Policy = "same", Roles = "r2", AuthenticationSchemes = "x")]
        [RequirePermission("a", Policy = "same", Roles = "r1", AuthenticationSchemes = "y")]
        [RequirePermission("a", Policy = "same", Roles = "r1", AuthenticationSchemes = "x")]
        public Task<Result> ReadAsync(int page, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Manifest : IApplicationManifest
    {
        public IReadOnlyList<ApplicationDomainDefinition> Domains => [];
        public IReadOnlyList<ApplicationRoleDefinition> Roles => [];
        public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
        public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        [
            new("Sales.Query.Read", "Sales", "orders", nameof(IQuery.ReadAsync), OperationIntent.Query,
                OperationPlacement.LocalWhenAvailable, typeof(IQuery).GetMethod(nameof(IQuery.ReadAsync)), null, null,
                new OperationExecutionBinding<Reader, int, Result>("Sales.Query.Read",
                    typeof(Reader).GetMethod(nameof(Reader.ReadAsync))!, typeof(IQuery).GetMethod(nameof(IQuery.ReadAsync)),
                    OperationIntent.Query, args => (int)args[0]!, (reader, page, token) => reader.ReadAsync(page, token)))
        ];
    }
}
