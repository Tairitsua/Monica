using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationScalarValueCodecTests
{
    [Theory]
    [InlineData(ConfigurationValueKind.Integer, "12e")]
    [InlineData(ConfigurationValueKind.Integer, "--")]
    [InlineData(ConfigurationValueKind.Integer, "9223372036854775808")]
    [InlineData(ConfigurationValueKind.Decimal, "1,2")]
    [InlineData(ConfigurationValueKind.Decimal, "12e")]
    [InlineData(ConfigurationValueKind.Floating, "--")]
    public void Invalid_numeric_draft_retains_text_without_a_stored_value(ConfigurationValueKind kind, string text)
    {
        var result = Convert(kind, text);

        Assert.False(result.IsValid);
        Assert.Equal(text, result.DisplayValue);
        Assert.NotNull(result.ValidationError);
        Assert.Null(result.StoredValue);
    }

    [Theory]
    [InlineData(ConfigurationValueKind.Integer, "", "null")]
    [InlineData(ConfigurationValueKind.Integer, "9223372036854775807", "9223372036854775807")]
    [InlineData(ConfigurationValueKind.Decimal, "-1.25", "-1.25")]
    [InlineData(ConfigurationValueKind.Floating, "12e2", "1200")]
    public void Valid_numeric_draft_uses_invariant_json(ConfigurationValueKind kind, string text, string expected)
    {
        var result = Convert(kind, text);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.StoredValue?.Json);
    }

    private static ConfigurationScalarValueResult Convert(ConfigurationValueKind kind, string text) =>
        ConfigurationScalarValueCodec.ConvertDisplayValue(new ConfigurationNodeDefinition
        {
            Name = "Threshold",
            NodeKey = "Threshold",
            RelativePath = LogicalPath.FromProperties("Threshold"),
            ClrTypeName = "System.Decimal",
            NodeKind = ConfigurationNodeKind.Scalar,
            ValueKind = kind
        }, text, new EchoStringLocalizer<ConfigurationUIResource>());
}
