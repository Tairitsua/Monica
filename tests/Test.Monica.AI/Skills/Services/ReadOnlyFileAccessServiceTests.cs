using AwesomeAssertions;
using Monica.AI.Skills.Services;

namespace Test.Monica.AI.Skills.Services;

public sealed class ReadOnlyFileAccessServiceTests
{
    private const string SEARCH_PATH = "/roots/work/sub";

    [Theory]
    [InlineData("--version")]
    [InlineData("-zzz-unknown")]
    [InlineData("--")]
    [InlineData("-")]
    public void BuildSearchArguments_WhenPatternStartsWithDash_ShouldPassItAfterEndOfOptions(string pattern)
    {
        var arguments = ReadOnlyFileAccessService.BuildSearchArguments(
            pattern,
            SEARCH_PATH,
            glob: null,
            ignoreCase: false,
            contextLines: 0,
            maxSearchLineCharacters: 500);

        arguments.TakeLast(3).Should().Equal("--", pattern, SEARCH_PATH);
    }

    [Fact]
    public void BuildSearchArguments_WhenOptionalFiltersAreSet_ShouldPassThemBeforeEndOfOptions()
    {
        var arguments = ReadOnlyFileAccessService.BuildSearchArguments(
            "needle",
            SEARCH_PATH,
            glob: " *.cs ",
            ignoreCase: true,
            contextLines: 2,
            maxSearchLineCharacters: 120);

        arguments.Should().ContainInOrder(
            "--max-columns", "120",
            "-i",
            "-C", "2",
            "--glob", "*.cs",
            "--", "needle", SEARCH_PATH);
    }
}
