using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Monica.WebApi.Crud.Abstractions;
using Monica.WebApi.Crud.Services.Support;
using Xunit;

namespace Test.Monica.Generators.AutoController;

public sealed class ConventionalRouteTests
{
    [Theory]
    [InlineData(nameof(Actions.GetOrderV2ItemAsync), "api/url-value/{id}/order-v2Item")]
    [InlineData(nameof(Actions.GetAPI2ResponseAsync), "api/url-value/{id}/api2Response")]
    [InlineData(nameof(Actions.GetOrderIDAsync), "api/url-value/{id}/order-iD")]
    [InlineData(nameof(Actions.GetAsync), "api/url-value/{Area}/{Number}")]
    public void Build_PreservesAcronymsAndExpandsOnlyCompositeKeys(string name, string expected)
    {
        var method = typeof(Actions).GetMethod(name)!;
        var action = new ActionModel(method, []) { ActionName = name };
        action.Parameters.Add(new ParameterModel(method.GetParameters().Single(), []) { ParameterName = "id" });

        new ConventionalRouteBuilder(new Resolver()).Build("api", "URLValue", action, "GET").Should().Be(expected);
    }

    private static class Actions
    {
        public static void GetOrderV2ItemAsync(Guid? id) { }
        public static void GetAPI2ResponseAsync(DayOfWeek? id) { }
        public static void GetOrderIDAsync(int id) { }
        public static void GetAsync(CompositeKey id) { }

        public sealed record CompositeKey(string Area, int Number);
    }

    private sealed class Resolver : IConventionalHttpMethodResolver
    {
        public string Resolve(string actionName) => "GET";
        public string RemovePrefix(string actionName, string httpMethod) => actionName[3..];
    }
}
