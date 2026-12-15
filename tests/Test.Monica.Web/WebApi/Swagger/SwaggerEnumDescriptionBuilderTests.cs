using System.ComponentModel;
using Monica.WebApi.Swagger.Models;
using Monica.WebApi.Swagger.Services.Support;
using Xunit;

namespace Test.Monica.Web.WebApi.Swagger;

public sealed class SwaggerEnumDescriptionBuilderTests
{
    [Fact]
    public void Build_WhenReusingAnEnum_ShouldResolveMissingAttributesOnceAndIsolateMutableNodes()
    {
        var lookups = new List<string>();
        var builder = new SwaggerEnumDescriptionBuilder(ESwaggerEnumDescriptionSource.Both, field =>
        {
            lookups.Add(field.Name);
            return "From XML";
        }, includeDescriptions: true);

        var first = builder.Build(typeof(State));
        first.Names.Clear();
        first.Descriptions!.Clear();
        var (names, descriptions, text) = builder.Build(typeof(State));

        Assert.Equal([nameof(State.Complete)], lookups);
        Assert.Equal("""["Initial","Complete"]""", names.ToJsonString());
        Assert.Equal("""["From attribute","From XML"]""", descriptions!.ToJsonString());
        Assert.Equal("0 = Initial (From attribute)\n\n18446744073709551615 = Complete (From XML)", text);

        var other = new SwaggerEnumDescriptionBuilder(ESwaggerEnumDescriptionSource.XmlComments,
            _ => "Other host", includeDescriptions: false).Build(typeof(State));
        Assert.Null(other.Descriptions);
        Assert.Contains("0 = Initial (Other host)", other.Text);
    }

    private enum State : ulong
    {
        [Description("From attribute")]
        Initial,
        Complete = ulong.MaxValue
    }
}
