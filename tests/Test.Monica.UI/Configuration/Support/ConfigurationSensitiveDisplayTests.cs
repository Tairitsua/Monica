using System.Text.Json.Nodes;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationSensitiveDisplayTests
{
    [Fact]
    public void JsonDisplayFormatter_ShouldMaskOnlyDeclaredFieldsCaseInsensitively()
    {
        var root = UnifiedVersionPrivacyTestData.Definition().Root with
        {
            Children =
            [
                UnifiedVersionPrivacyTestData.Node("Secret") with { IsSensitive = true },
                UnifiedVersionPrivacyTestData.Node("Empty") with { IsSensitive = true },
                UnifiedVersionPrivacyTestData.Node("Null") with { IsSensitive = true }
            ]
        };
        var formatted = JsonNode.Parse(ConfigurationJsonDisplayFormatter.Format(
            """{"sEcReT":"credential","Empty":"","Null":null,"Unknown":"public"}""", root, "masked"))!;
        Assert.Equal("masked", formatted["sEcReT"]!.GetValue<string>());
        Assert.Equal("", formatted["Empty"]!.GetValue<string>());
        Assert.Null(formatted["Null"]);
        Assert.Equal("public", formatted["Unknown"]!.GetValue<string>());
    }

    [Fact]
    public void SourceFileFormatter_ShouldMaskKnownSensitiveFieldsInCommentedJson()
    {
        var definition = UnifiedVersionPrivacyTestData.Definition() with
        {
            SectionPath = "Root:Nested",
            Root = UnifiedVersionPrivacyTestData.Definition().Root with
            { Children = [UnifiedVersionPrivacyTestData.Node("Secret") with { IsSensitive = true }] }
        };
        const string raw = """{"root:nested":{"secret":"private","other":"public"}}""";
        var masked = ConfigurationJsonDisplayFormatter.FormatSourceFile(raw, [definition], "masked", false, out var sensitive);
        Assert.True(sensitive);
        Assert.DoesNotContain("private", masked);
        Assert.Contains("public", masked);
        Assert.Equal(raw, ConfigurationJsonDisplayFormatter.FormatSourceFile(raw, [definition], "masked", true, out sensitive));
        Assert.True(sensitive);
    }

    [Fact]
    public void KnownSensitiveObject_ShouldMaskItsContentsWithoutChangingEmptyContainers()
    {
        var root = UnifiedVersionPrivacyTestData.Definition().Root with { IsSensitive = true };
        Assert.DoesNotContain("private", ConfigurationJsonDisplayFormatter.Format("""{"Value":"private"}""", root, "masked"));
        Assert.Equal("{}", ConfigurationJsonDisplayFormatter.Format("{}", root, "masked"));
        Assert.Equal("null", ConfigurationJsonDisplayFormatter.Format("null", root, "masked"));
    }

    [Fact]
    public void SensitivePathResolver_ShouldUseDeclaredAncestorAndNeverGuessUnknown()
    {
        var root = UnifiedVersionPrivacyTestData.Definition().Root with { IsSensitive = true };
        Assert.True(ConfigurationNodes.Resolve(root, LogicalPath.FromProperties("Value"))!.IsSensitive);
        Assert.Null(ConfigurationNodes.Resolve(root, LogicalPath.FromProperties("Unknown")));
    }
}
