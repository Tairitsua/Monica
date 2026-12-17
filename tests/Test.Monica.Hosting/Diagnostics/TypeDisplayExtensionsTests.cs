using AwesomeAssertions;
using Xunit;
using Monica.Core.Diagnostics;

namespace Test.Monica.Hosting.Diagnostics;

public sealed class TypeDisplayExtensionsTests
{
    [Theory]
    [InlineData(typeof(List<string>[]), "System.Collections.Generic.List<System.String>[]")]
    [InlineData(typeof(List<string>[,]), "System.Collections.Generic.List<System.String>[,]")]
    [InlineData(typeof(List<string>[,,]), "System.Collections.Generic.List<System.String>[,,]")]
    [InlineData(typeof(List<string>[][]), "System.Collections.Generic.List<System.String>[][]")]
    [InlineData(typeof(List<string[]>[]), "System.Collections.Generic.List<System.String[]>[]")]
    [InlineData(typeof(List<List<string>[]>), "System.Collections.Generic.List<System.Collections.Generic.List<System.String>[]>")]
    [InlineData(typeof(Dictionary<string, List<int[]>[]>[,]), "System.Collections.Generic.Dictionary<System.String,System.Collections.Generic.List<System.Int32[]>[]>[,]")]
    public void GetCleanFullName_WhenArraysContainGenericTypes_ShouldPreserveShapeWithoutAssemblyIdentity(Type type, string expected)
    {
        var name = type.GetCleanFullName();

        name.Should().Be(expected);
    }

    [Fact]
    public void GetCleanFullName_WhenArrayHasOneNonVectorDimension_ShouldPreserveItsArrayKind()
    {
        var type = typeof(List<string>).MakeArrayType(1);

        type.GetCleanFullName().Should().Be("System.Collections.Generic.List<System.String>[*]");
    }

    [Fact]
    public void OpenGeneric_WhenFormattingRegistration_ShouldStopAtParameterNames()
    {
        typeof(Dictionary<,>).GetCleanFullName().Should().Be("System.Collections.Generic.Dictionary<TKey,TValue>");
        typeof(List<>).GetCleanName().Should().Be("List<T>");
        typeof(List<>).GetGenericArguments()[0].GetCleanFullName().Should().Be("T");
    }

    [Fact]
    public void NestedGeneric_ShouldAssignEachArgumentToItsDeclaringType()
    {
        typeof(Dictionary<string, int>.KeyCollection).GetCleanName().Should().Be("Dictionary<String,Int32>.KeyCollection");
        typeof(Outer<int>.Inner<string>).GetCleanName().Should().Be("TypeDisplayExtensionsTests.Outer<Int32>.Inner<String>");
    }

    private sealed class Outer<T>
    {
        public sealed class Inner<TValue>;
    }
}
