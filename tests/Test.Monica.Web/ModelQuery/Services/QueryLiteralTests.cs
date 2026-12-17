using Monica.ApplicationModel.ModelQuery.Annotations;
using Monica.WebApi.ModelQuery.Services;
using Xunit;

namespace Test.Monica.WebApi.ModelQuery.Services;

public sealed class QueryLiteralTests
{
    [Theory]
    [InlineData(" YES ", true)]
    [InlineData("Off", false)]
    [InlineData("正确", true)]
    public void BooleanFilters_ShouldRecognizeLocalizedValues(string input, bool expected)
    {
        Assert.True(QueryLiterals.TryParseBoolean(input, out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Punctuation_ShouldPreserveAsciiAndExpandEllipses()
    {
        Assert.Equal("Wait... \"okay\".", QueryLiterals.NormalizePunctuation("Wait… “okay”。"));
    }

    [Fact]
    public void Aliases_ShouldResolveExactValuesAndRejectEmptySearches()
    {
        Assert.True(QueryEnumAliases.TryParse("primary", out Status value));
        Assert.Equal(Status.First, value);
        Assert.Equal("primary", QueryEnumAliases.First(value));
        Assert.Empty(QueryEnumAliases.Find(typeof(Status), string.Empty));
        Assert.Contains(Status.First, QueryEnumAliases.Find(typeof(Status), "PRIMARY"));
    }

    private enum Status
    {
        [EnumAlias("primary", "first")]
        First,
        Second
    }
}
