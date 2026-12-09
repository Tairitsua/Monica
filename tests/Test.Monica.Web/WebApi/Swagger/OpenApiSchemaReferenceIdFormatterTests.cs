using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Monica.WebApi.Swagger.Services.Support;
using Xunit;

namespace Test.Monica.Web.WebApi.Swagger;

public sealed class OpenApiSchemaReferenceIdFormatterTests
{
    private static readonly JsonSerializerOptions OPTIONS = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    [Fact]
    public void Format_WhenTypesAreInlined_ShouldPreserveNativeDecision()
    {
        var format = OpenApiSchemaReferenceIdFormatter.Create();
        Assert.Null(format(OPTIONS.GetTypeInfo(typeof(int))));
        Assert.Null(format(OPTIONS.GetTypeInfo(typeof(string))));
        Assert.Null(format(OPTIONS.GetTypeInfo(typeof(Sample[]))));
        Assert.Null(format(OPTIONS.GetTypeInfo(typeof(List<Sample>))));
        Assert.Null(format(OPTIONS.GetTypeInfo(typeof(Dictionary<string, Sample>))));
    }

    [Fact]
    public void Format_WhenTypesAreNamed_ShouldEncodeQualifiedAndGenericNames()
    {
        var format = OpenApiSchemaReferenceIdFormatter.Create();
        Assert.Equal(typeof(TopLevelSample).FullName, format(OPTIONS.GetTypeInfo(typeof(TopLevelSample))));
        Assert.Equal(typeof(Sample).FullName!.Replace('+', '.'), format(OPTIONS.GetTypeInfo(typeof(Sample))));
        var generic = format(OPTIONS.GetTypeInfo(typeof(Generic<Sample[], Dictionary<string, TopLevelSample>>)));
        Assert.Matches("^[A-Za-z0-9._-]+$", generic!);
        Assert.Equal(generic, format(OPTIONS.GetTypeInfo(typeof(Generic<Sample[], Dictionary<string, TopLevelSample>>))));
    }

    [Fact]
    public void Format_WhenDistinctTypesCollide_ShouldIdentifyBothClrTypesAndComponentId()
    {
        const string id = "Fixture.Collision";
        static Type Define(string assembly, string name) => AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName(assembly), AssemblyBuilderAccess.Run).DefineDynamicModule("Fixture").DefineType(name,
            TypeAttributes.Public).CreateType()!;
        var first = Define("SchemaCollisionOne", id);
        var second = Define("SchemaCollisionTwo", id);
        var format = OpenApiSchemaReferenceIdFormatter.Create();
        Assert.Equal(id, format(OPTIONS.GetTypeInfo(first)));
        var exception = Assert.Throws<InvalidOperationException>(() => format(OPTIONS.GetTypeInfo(second)));
        Assert.Contains(first.AssemblyQualifiedName!, exception.Message);
        Assert.Contains(second.AssemblyQualifiedName!, exception.Message);
        Assert.Contains(id, exception.Message);
        Assert.Equal(id, OpenApiSchemaReferenceIdFormatter.Create()(OPTIONS.GetTypeInfo(second)));
    }

    public sealed class Sample;
    public sealed class Generic<TFirst, TSecond>;
}

public sealed class TopLevelSample;
