using Monica.Core.XmlDocumentation;
using Xunit;

namespace Test.Monica.Web.WebApi.Swagger;

public sealed class XmlDocumentationMemberIdTests
{
    [Fact]
    public void GetId_WhenMemberUsesNestedGenericDeclarations_ShouldMatchCompilerIdentifiers()
    {
        const string prefix = "Test.Monica.Web.WebApi.Swagger.XmlDocumentationMemberIdTests.Outer`1.Inner`1";
        var type = typeof(Outer<int>.Inner<string>);
        Assert.Equal($"T:{prefix}", XmlDocumentationMemberId.GetId(type));
        Assert.Equal($"P:{prefix}.Value", XmlDocumentationMemberId.GetId(type.GetProperty("Value")!));
        Assert.Equal($"F:{prefix}.Count", XmlDocumentationMemberId.GetId(type.GetField("Count")!));
        Assert.Equal($"M:{prefix}.Handle``1(System.Collections.Generic.Dictionary{{`0,System.Collections.Generic.List{{`1[]}}}},``0[0:,0:]@)",
            XmlDocumentationMemberId.GetId(type.GetMethod("Handle")!));
    }

    public sealed class Outer<T> where T : notnull
    {
        public sealed class Inner<U>
        {
            public U? Value { get; set; }
            public int Count;

            public void Handle<V>(Dictionary<T, List<U[]>> mapping, ref V[,] values) { }
        }
    }
}
