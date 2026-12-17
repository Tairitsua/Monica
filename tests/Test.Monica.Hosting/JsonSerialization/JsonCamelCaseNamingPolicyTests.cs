using Monica.Core.JsonSerialization.Services.Support;
using Xunit;

namespace Test.Monica.Hosting.JsonSerialization;

public sealed class JsonCamelCaseNamingPolicyTests
{
    [Theory]
    [InlineData("URLValue", "urlValue")]
    [InlineData("API2Response", "api2Response")]
    [InlineData("API_Key", "api_Key")]
    [InlineData("API", "api")]
    [InlineData("OrderV2Item", "orderV2Item")]
    [InlineData("A", "a")]
    [InlineData("alreadyCamel", "alreadyCamel")]
    [InlineData("", "")]
    public void ConvertName_ShouldPreserveExistingFieldNames(string name, string expected)
    {
        Assert.Equal(expected, JsonCamelCaseNamingPolicy.Instance.ConvertName(name));
    }
}
