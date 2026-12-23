using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.AI.Abstractions;
using Monica.AI.Skills.Models;
using Monica.AI.Skills.Services;
using NSubstitute;

namespace Test.Monica.AI.Skills.Services;

public sealed class ReadOnlyFileAccessServiceTests
{
    private const string SEARCH_PATH = "/roots/work/sub";

    [Theory]
    [InlineData("needle")]
    [InlineData("--version")]
    [InlineData("-zzz-unknown")]
    [InlineData("--")]
    [InlineData("-")]
    [InlineData("  needle  ")]
    public void BuildSearchArguments_WhenOptionalFiltersAreAbsent_ShouldPreserveOrderedArguments(string pattern)
    {
        var arguments = ReadOnlyFileAccessService.BuildSearchArguments(
            pattern,
            SEARCH_PATH,
            glob: null,
            ignoreCase: false,
            contextLines: 0,
            maxSearchLineCharacters: 500);

        arguments.Should().Equal(
            "--json",
            "--max-columns", "500",
            "--max-columns-preview",
            "--hidden",
            "--glob", "!.git/**",
            "--glob", "!.hg/**",
            "--glob", "!.svn/**",
            "--", pattern, SEARCH_PATH);
    }

    [Theory]
    [InlineData(" *.cs ", "*.cs")]
    [InlineData(" -notes*.md ", "-notes*.md")]
    public void BuildSearchArguments_WhenOptionalFiltersAreSet_ShouldPassThemBeforeEndOfOptions(string glob, string expectedGlob)
    {
        var arguments = ReadOnlyFileAccessService.BuildSearchArguments(
            "needle",
            SEARCH_PATH,
            glob,
            ignoreCase: true,
            contextLines: 2,
            maxSearchLineCharacters: 120);

        arguments.Should().Equal(
            "--json",
            "--max-columns", "120",
            "--max-columns-preview",
            "-i",
            "-C", "2",
            "--hidden",
            "--glob", "!.git/**",
            "--glob", "!.hg/**",
            "--glob", "!.svn/**",
            "--glob", expectedGlob,
            "--", "needle", SEARCH_PATH);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \t")]
    public void BuildListArguments_WhenGlobIsAbsent_ShouldEndOptionsBeforePath(string? glob)
    {
        var arguments = ReadOnlyFileAccessService.BuildListArguments(SEARCH_PATH, glob);

        arguments.Should().Equal(
            "--files",
            "--hidden",
            "--glob", "!.git/**",
            "--glob", "!.hg/**",
            "--glob", "!.svn/**",
            "--", SEARCH_PATH);
    }

    [Theory]
    [InlineData(" *.cs ", "*.cs")]
    [InlineData(" -notes*.md ", "-notes*.md")]
    public void BuildListArguments_WhenGlobIsSet_ShouldPassItBeforeEndOfOptions(string glob, string expectedGlob)
    {
        var arguments = ReadOnlyFileAccessService.BuildListArguments(SEARCH_PATH, glob);

        arguments.Should().Equal(
            "--files",
            "--hidden",
            "--glob", "!.git/**",
            "--glob", "!.hg/**",
            "--glob", "!.svn/**",
            "--glob", expectedGlob,
            "--", SEARCH_PATH);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildProcessStartInfo_WhenOperationArgumentsAreValid_ShouldPrependNoConfig(bool listFiles)
    {
        var arguments = listFiles
            ? ReadOnlyFileAccessService.BuildListArguments(SEARCH_PATH, "*.cs")
            : ReadOnlyFileAccessService.BuildSearchArguments("needle", SEARCH_PATH, "*.cs", true, 2, 500);

        var startInfo = ReadOnlyFileAccessService.BuildProcessStartInfo(null, arguments);

        startInfo.ArgumentList.First().Should().Be("--no-config");
        startInfo.ArgumentList.Skip(1).Should().Equal(arguments);
    }

    [Theory]
    [InlineData(null, "rg")]
    [InlineData(" \t", "rg")]
    [InlineData("custom-rg", "custom-rg")]
    public void BuildProcessStartInfo_WhenExecutablePathIsProvided_ShouldPreserveProcessSettings(string? executablePath, string expectedFileName)
    {
        var startInfo = ReadOnlyFileAccessService.BuildProcessStartInfo(executablePath, []);

        startInfo.FileName.Should().Be(expectedFileName);
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.CreateNoWindow.Should().BeTrue();
        startInfo.RedirectStandardOutput.Should().BeTrue();
        startInfo.RedirectStandardError.Should().BeTrue();
        startInfo.StandardOutputEncoding.Should().Be(Encoding.UTF8);
        startInfo.StandardErrorEncoding.Should().Be(Encoding.UTF8);
    }

    [Theory]
    [InlineData("needle\0suffix", "*.cs")]
    [InlineData("needle", "*.cs\0suffix")]
    public void BuildProcessStartInfo_WhenSearchArgumentContainsNul_ShouldRejectIt(string pattern, string glob)
    {
        var arguments = ReadOnlyFileAccessService.BuildSearchArguments(pattern, SEARCH_PATH, glob, false, 0, 500);

        Action act = () => ReadOnlyFileAccessService.BuildProcessStartInfo(null, arguments);

        act.Should().Throw<ArgumentException>().WithMessage("*NUL*").WithParameterName("arguments");
    }

    [Theory]
    [InlineData(SEARCH_PATH + "\0suffix", "*.cs")]
    [InlineData(SEARCH_PATH, "*.cs\0suffix")]
    public void BuildProcessStartInfo_WhenListArgumentContainsNul_ShouldRejectIt(string listPath, string glob)
    {
        var arguments = ReadOnlyFileAccessService.BuildListArguments(listPath, glob);

        Action act = () => ReadOnlyFileAccessService.BuildProcessStartInfo(null, arguments);

        act.Should().Throw<ArgumentException>().WithMessage("*NUL*").WithParameterName("arguments");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public async Task SearchFilesAsync_WhenPatternIsWhitespace_ShouldRejectIt(string pattern)
    {
        var service = new ReadOnlyFileAccessService(
            new ReadOnlyFileAccessOptions(),
            Substitute.For<ITokenCountProvider>(),
            NullLogger<ReadOnlyFileAccessService>.Instance);

        Func<Task> act = () => service.SearchFilesAsync(
            "workspace", pattern, null, null, false, 0, 0, 50, TestContext.Current.CancellationToken);

        var exception = await act.Should().ThrowAsync<ArgumentException>();
        exception.Which.ParamName.Should().Be("pattern");
    }

    [Theory]
    [InlineData("group/ATTACHMENTS")]
    [InlineData(".obsidian")]
    [InlineData("group/../.git")]
    public async Task ExcludedEntries_ShouldBeRejectedBeforeOpeningAFileOrStartingASearch(string path)
    {
        var service = new ReadOnlyFileAccessService(
            new ReadOnlyFileAccessOptions
            {
                Roots = [new("docs", AppContext.BaseDirectory, excludedNames: ["attachments", ".obsidian", ".git"])]
            }, Substitute.For<ITokenCountProvider>(), NullLogger<ReadOnlyFileAccessService>.Instance);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadFileAsync("docs", $"{path}/item.md", 1, 20, null, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListFilesAsync("docs", path, "**/*", 0, 50, ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SearchFilesAsync("docs", "item", path, "*.md", false, 0, 0, 50, ct));
    }

    [Fact]
    public void RootFilters_ShouldApplyHostExclusionsAfterModelGlobs()
    {
        var search = ReadOnlyFileAccessService.BuildSearchArguments("x", SEARCH_PATH, "**/*.md", false, 0, 100, ["attachments"]);
        var list = ReadOnlyFileAccessService.BuildListArguments(SEARCH_PATH, "**/*.md", ["attachments"]);
        foreach (var args in new[] { search, list })
            args.Should().ContainInOrder("**/*.md", "--iglob", "!**/attachments", "--iglob", "!**/attachments/**", "--");

        Assert.Throws<ArgumentException>(() =>
            new ReadOnlyFileAccessRootRegistration("docs", ".", excludedNames: ["**/*.txt"]));
    }
}
