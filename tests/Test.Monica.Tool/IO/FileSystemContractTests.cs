using Monica.Tool.IO;

namespace Test.Monica.Tool.IO;

public sealed class FileSystemContractTests
{
    [Fact]
    public void ReadEmbeddedResource_WhenResourceDoesNotExist_ShouldReturnNull()
    {
        FileSystem.ReadEmbeddedResource($"missing-{Guid.NewGuid():N}.txt").Should().BeNull();
    }

    [Theory]
    [InlineData("IO.Resources.Embedded.txt")]
    [InlineData("Test.Monica.Tool.IO.Resources.Embedded.txt")]
    public void ReadEmbeddedResource_WhenResourceExists_ShouldResolveShortAndManifestNames(string resourceName)
    {
        FileSystem.ReadEmbeddedResource(resourceName).Should().Be("embedded resource content\n");
    }
}
