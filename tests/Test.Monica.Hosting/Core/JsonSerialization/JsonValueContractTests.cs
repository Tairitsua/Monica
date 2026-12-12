using System.Globalization;
using System.Text.Json;
using Monica.Core.JsonSerialization.Annotations;
using Monica.Core.JsonSerialization.Converters;
using Xunit;

namespace Test.Monica.Core.JsonSerialization;

public sealed class JsonValueContractTests
{
    private static readonly JsonSerializerOptions OPTIONS = new()
    {
        Converters = { new LongToStringJsonConverter(), new EnumFormatValueJsonConverterFactory() }
    };

    [Fact]
    public void Int64_WhenCultureUsesAnotherNegativeSign_ShouldKeepInvariantWireValues()
    {
        var original = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "−";
        try
        {
            CultureInfo.CurrentCulture = culture;
            Assert.Equal("\"-9223372036854775808\"", JsonSerializer.Serialize(long.MinValue, OPTIONS));
            Assert.Equal(-5L, JsonSerializer.Deserialize<long>("\"-5\"", OPTIONS));
            Assert.Equal(-5L, JsonSerializer.Deserialize<long>("-5", OPTIONS));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Int64_WhenTextIsOutOfRange_ShouldReportAJsonError()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<long>("\"9223372036854775808\"", OPTIONS));
    }

    [Fact]
    public void FormattedEnum_WhenNumeric_ShouldHonorTheUnderlyingRange()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Mode>("256", OPTIONS));
        Assert.Equal(Wide.Large, JsonSerializer.Deserialize<Wide>("4294967296", OPTIONS));
    }

    [Fact]
    public void FormattedEnum_WhenNullable_ShouldUseTheSameWireNamesAndPreserveNull()
    {
        Assert.Equal("\"V/F\"", JsonSerializer.Serialize<Mode?>(Mode.Variable, OPTIONS));
        Assert.Equal(Mode.Variable, JsonSerializer.Deserialize<Mode?>("\"V/F\"", OPTIONS));
        Assert.Equal(Mode.Variable, JsonSerializer.Deserialize<Mode>("\"variable\"", OPTIONS));
        Assert.Equal(Mode.Fixed, JsonSerializer.Deserialize<Mode>("0", OPTIONS));
        Assert.Null(JsonSerializer.Deserialize<Mode?>("null", OPTIONS));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"missing\"")]
    [InlineData("\"v/f\"")]
    public void FormattedEnum_WhenTextIsUnknown_ShouldRejectItForBothShapes(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Mode>(json, OPTIONS));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Mode?>(json, OPTIONS));
    }

    private enum Mode : byte
    {
        [EnumFormatValue("")] Fixed,
        [EnumFormatValue("V/F")] Variable
    }

    private enum Wide : long
    {
        [EnumFormatValue("large")] Large = 4294967296
    }
}
