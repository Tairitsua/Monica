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
        Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
        var operation = Assert.Single(root.GetProperty("operations").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("httpBinding").ValueKind);
        Assert.Equal(["Local", "CancellationToken"], operation.GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("source").GetString()));
        var policies = operation.GetProperty("authorization").GetProperty("policies").EnumerateArray();
        Assert.Equal(["a/r1/x", "a/r1/y", "a/r2/x", "b/r1/x"], policies.Select(p =>
            $"{p.GetProperty("permission")}/{p.GetProperty("roles")}/{p.GetProperty("authenticationSchemes")}"));
    }

    private interface IQuery
    {
        [RequirePermission("b", Policy = "same", Roles = "r1", AuthenticationSchemes = "x")]
        [RequirePermission("a", Policy = "same", Roles = "r2", AuthenticationSchemes = "x")]
        [RequirePermission("a", Policy = "same", Roles = "r1", AuthenticationSchemes = "y")]
        [RequirePermission("a", Policy = "same", Roles = "r1", AuthenticationSchemes = "x")]
        Task<Result> ReadAsync(int page, CancellationToken cancellationToken);
    }

    private sealed class Manifest : IApplicationManifest
    {
        public IReadOnlyList<ApplicationDomainDefinition> Domains => [];
        public IReadOnlyList<ApplicationRoleDefinition> Roles => [];
        public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
        public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        [
            new("Sales.IQuery.ReadAsync", "Sales", "orders", nameof(IQuery.ReadAsync), OperationIntent.Query,
                OperationPlacement.LocalWhenAvailable, ApplicationOperationExposure.LocalOnly,
                typeof(IQuery).GetMethod(nameof(IQuery.ReadAsync)), null)
        ];
    }
}
