using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationDebugLineTests
{
    [Fact]
    public void FromEntry_WhenMarked_ShouldProtectSearchAndCopyEvenAfterReveal()
    {
        var entry = new ConfigurationDebugEntry("Routing:Material", "first line\nsecond line", null, "routing", true);
        var line = ConfigurationDebugLine.FromEntry(entry, 7);

        Assert.Equal(7, line.Index);
        Assert.Equal("routing", line.DefinitionKey);
        Assert.DoesNotContain("second line", line.GetDisplayText(false));
        Assert.Equal(@"Routing:Material=first line\nsecond line", line.GetDisplayText(true));
        Assert.Equal("Routing:Material", line.SearchText);
        Assert.DoesNotContain("first line", line.MaskedText);
    }

    [Theory]
    [InlineData("Routing:Password", "sample")]
    [InlineData("Routing:Scheme", "Bearer")]
    public void FromEntry_WhenUnmarked_ShouldKeepNameAndValueSearchable(string path, string value)
    {
        var line = ConfigurationDebugLine.FromEntry(new(path, value, null, "routing", false), 0);

        Assert.False(line.IsSensitive);
        Assert.Equal($"{path}={value}", line.GetDisplayText(false));
        Assert.Equal(line.RawText, line.SearchText);
        Assert.Equal(line.RawText, line.MaskedText);
    }
}
