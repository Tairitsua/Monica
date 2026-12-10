using System.Text.Json.Nodes;
using System.Collections.Immutable;
using Monica.WebApi.UI.UISwagger.Models;
using Monica.WebApi.UI.UISwagger.Services;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Services;

public sealed class SwaggerPureServiceTests
{
    [Fact]
    public void Generate_WhenSchemaHasExplicitExamplesCompositionAndCycle_ShouldUseDeterministicFiniteValues()
    {
        var schema = new SwaggerSchemaModel
        {
            Type = "object",
            AllOf = [new SwaggerSchemaModel { Type = "object", Properties = [new("id", true, new SwaggerSchemaModel { Format = "uuid" })] }],
            Properties = [
                new("name", true, new SwaggerSchemaModel { DefaultJson = "\"example\"" }),
                new("next", false, new SwaggerSchemaModel { IsCircularReference = true }),
                new("enum", false, new SwaggerSchemaModel { EnumValues = [new("7", "Ready", null)] }),
                new("map", false, new SwaggerSchemaModel { Type = "object", AdditionalProperties = new SwaggerSchemaModel { Type = "boolean" } })]
        };
        var result = SwaggerSampleGenerator.Generate(schema);
        Assert.Equal(result, SwaggerSampleGenerator.Generate(schema));
        var json = JsonNode.Parse(result)!;
        Assert.Equal("example", json["name"]!.GetValue<string>());
        Assert.Null(json["next"]);
        Assert.Equal(7, json["enum"]!.GetValue<int>());
        Assert.False(json["map"]!["key"]!.GetValue<bool>());
        Assert.Equal("42", SwaggerSampleGenerator.Generate(schema, "42"));
    }

    [Fact]
    public void BuildRequest_WhenUsingQueryArraysAndBearer_ShouldEncodeValuesAndMaskSecrets()
    {
        var operation = new SwaggerOperationModel("key", "POST", "/items/{id}", null, null, null, [], false, false,
            [new("id", "Path", null, true, new()), new("q", "Query", null, false, new SwaggerSchemaModel { Type = "array" })],
            new SwaggerRequestBody(null, false, [new("application/json", new() { Type = "object" }, null)]), [], [[ "jwt" ]]);
        var doc = new SwaggerDocumentModel("doc", "Title", "v1", null, [], [operation],
            ImmutableDictionary<string, SwaggerSchemaModel>.Empty, ImmutableDictionary<string, string?>.Empty,
            [new("jwt", "Http", "bearer", null, null, null)], ImmutableDictionary<string, IReadOnlyList<SwaggerOperationUsage>>.Empty, "{}");
        var draft = new SwaggerRequestDraft(operation);
        draft.Parameters[("Path", "id")] = ["a/b"];
        draft.Parameters[("Query", "q")] = ["two words", "x&y"];
        draft.ChangeBody("{\"name\":\"O'Reilly\"}");
        var credentials = new Dictionary<string, SwaggerAuthCredential> { ["jwt"] = new("Bearer secret") };
        var request = SwaggerCurlBuilder.BuildRequest(doc, operation, draft, 0, new Uri("https://example.com/base/"), credentials, 100, true);
        Assert.Equal("https://example.com/base/items/a%2Fb?q=two%20words&q=x%26y", request.Url);
        Assert.Equal("Bearer ***", request.Headers["Authorization"]);
        Assert.Contains("O'\"'\"'Reilly", SwaggerCurlBuilder.Build(request));
        Assert.Contains("O''Reilly", SwaggerCurlBuilder.Build(request, true));
        Assert.DoesNotContain("secret", SwaggerCurlBuilder.Build(request));
    }

    [Fact]
    public void Decode_WhenBearerPrefixAndMalformedToken_ShouldReturnReadOnlyClaimsOrNull()
    {
        var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"sub\":\"user\",\"name\":\"Tester\",\"role\":[\"a\",\"b\"],\"exp\":1700000000}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var claims = SwaggerJwtPeek.Decode($"bEaReR x.{payload}.signature");
        Assert.Equal("user", claims!.Sub);
        Assert.Equal("a, b", claims.Role);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), claims.ExpUtc);
        Assert.Null(SwaggerJwtPeek.Decode("opaque"));
        Assert.Null(SwaggerJwtPeek.Decode("x.!.x"));
    }
}

