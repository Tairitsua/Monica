using AwesomeAssertions;
using Monica.UI.Diff;
using Monica.UI.Diff.Internal;
using Xunit;

namespace Test.Monica.UI.Diff;

public sealed class DiffHighlightServiceTests
{
    [Theory]
    [InlineData("abc", "abcXYZ", EDiffLineType.Added, 3, "XYZ")]
    [InlineData("abcXYZ", "abc", EDiffLineType.Deleted, 3, "XYZ")]
    [InlineData("A😀", "A😀尾🚀", EDiffLineType.Added, 3, "尾🚀")]
    [InlineData("A😀尾🚀", "A😀", EDiffLineType.Deleted, 3, "尾🚀")]
    public void ComputeCharacterDiff_WhenOnlySuffixChanges_ShouldReturnCompleteSideRelativeUtf16Range(
        string oldText, string newText, EDiffLineType type, int start, string content)
    {
        var ranges = CharacterChanges(oldText, newText);

        AssertRanges(ranges, (type, start, content.Length, content));
    }

    [Fact]
    public void ComputeCharacterDiff_WhenNoCharactersAreShared_ShouldReturnBothCompleteSides()
    {
        var ranges = CharacterChanges("abc", "XYZ");

        AssertRanges(ranges, (EDiffLineType.Deleted, 0, 3, "abc"), (EDiffLineType.Added, 0, 3, "XYZ"));
    }

    [Fact]
    public void ComputeCharacterDiff_WhenInteriorReplacementAndSuffixAdditionCoexist_ShouldRetainBothChanges()
    {
        var ranges = CharacterChanges("abc", "axcZ");

        AssertRanges(ranges,
            (EDiffLineType.Deleted, 1, 1, "b"),
            (EDiffLineType.Added, 1, 1, "x"),
            (EDiffLineType.Added, 3, 1, "Z"));
    }

    [Fact]
    public void ComputeCharacterDiff_WhenChangesAreSeparatedBySharedCharacters_ShouldKeepDistinctCoordinates()
    {
        var ranges = CharacterChanges("a1b2c3d", "aXbYcZd");

        AssertRanges(ranges,
            (EDiffLineType.Deleted, 1, 1, "1"), (EDiffLineType.Added, 1, 1, "X"),
            (EDiffLineType.Deleted, 3, 1, "2"), (EDiffLineType.Added, 3, 1, "Y"),
            (EDiffLineType.Deleted, 5, 1, "3"), (EDiffLineType.Added, 5, 1, "Z"));
    }

    [Theory]
    [InlineData("", "xyz", EDiffLineType.Added)]
    [InlineData("xyz", "", EDiffLineType.Deleted)]
    [InlineData("", "😀尾", EDiffLineType.Added)]
    [InlineData("😀尾", "", EDiffLineType.Deleted)]
    public void ComputeCharacterDiff_WhenOneSideIsEmpty_ShouldReturnEntireOtherSide(
        string oldText, string newText, EDiffLineType type)
    {
        var ranges = CharacterChanges(oldText, newText);
        var content = type == EDiffLineType.Added ? newText : oldText;

        AssertRanges(ranges, (type, 0, content.Length, content));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("unchanged😀", "unchanged😀")]
    public void ComputeCharacterDiff_WhenTextsAreIdentical_ShouldReturnNoRanges(string oldText, string newText)
    {
        CharacterChanges(oldText, newText).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComputeCharacterDiff_WhenEmptySideComparisonExceedsDetailLimit_ShouldPreserveFastPath(bool addition)
    {
        var text = new string('x', 1001);
        var ranges = CharacterChanges(addition ? "" : text, addition ? text : "");

        AssertRanges(ranges, (addition ? EDiffLineType.Added : EDiffLineType.Deleted, 0, text.Length, text));
    }

    [Theory]
    [InlineData(EDiffHighlightMode.Character)]
    [InlineData(EDiffHighlightMode.Mixed)]
    public void Highlight_WhenEligibleLineHasAddedSuffix_ShouldPreserveInputsNumberingAndModifiedStatistics(EDiffHighlightMode mode)
    {
        var result = Compare("same\nabc", "same\nabcZ", new() { Mode = mode });

        result.Lines.Select(line => (line.Type, line.OldLineNumber, line.NewLineNumber, line.OldContent, line.NewContent))
            .Should().Equal(
                (EDiffLineType.Unchanged, 1, 1, "same", "same"),
                (EDiffLineType.Modified, 2, 2, "abc", "abcZ"));
        AssertRanges(result.Lines[1].CharacterDiffs!, (EDiffLineType.Added, 3, 1, "Z"));
        AssertStatistics(result.Statistics, 0, 0, 1, 1, 2, 2);
    }

    [Fact]
    public void Highlight_WhenConfigurationUsesDefaultLineMode_ShouldKeepSeparateAddedDeletedLinesAndStatistics()
    {
        var result = Compare("same\nabc", "same\nabcZ");

        result.Options.Mode.Should().Be(EDiffHighlightMode.Line);
        result.Lines.Select(line => (line.Type, line.OldLineNumber, line.NewLineNumber, line.OldContent, line.NewContent))
            .Should().Equal(
                (EDiffLineType.Unchanged, 1, 1, "same", "same"),
                (EDiffLineType.Deleted, 2, 0, "abc", ""),
                (EDiffLineType.Added, 0, 2, "", "abcZ"));
        result.Lines.Should().OnlyContain(line => line.CharacterDiffs == null);
        AssertStatistics(result.Statistics, 1, 1, 0, 1, 2, 2);
    }

    [Fact]
    public void ComputeDiff_WhenNormalizedLinesAreEqual_ShouldKeepOriginalTextAndNoCharacterRanges()
    {
        var lines = Compare("  AbC  ", "abc",
            new() { Mode = EDiffHighlightMode.Character, IgnoreCase = true, IgnoreWhitespace = true }).Lines;

        var line = lines.Should().ContainSingle().Subject;
        line.Type.Should().Be(EDiffLineType.Unchanged);
        line.OldContent.Should().Be("  AbC  ");
        line.NewContent.Should().Be("abc");
        line.OldLineNumber.Should().Be(1);
        line.NewLineNumber.Should().Be(1);
        line.CharacterDiffs.Should().BeNull();
    }

    [Theory]
    [InlineData(EDiffHighlightMode.Character)]
    [InlineData(EDiffHighlightMode.Mixed)]
    public void ComputeDiff_WhenConfiguredCharacterLimitIsExceeded_ShouldKeepSeparateLineChanges(EDiffHighlightMode mode)
    {
        var lines = Compare("abc", "abcZ",
            new() { Mode = mode, MaxCharacterDiffLength = 3 }).Lines;

        lines.Select(line => line.Type).Should().Equal(EDiffLineType.Deleted, EDiffLineType.Added);
        lines.Should().OnlyContain(line => line.CharacterDiffs == null);
    }

    [Fact]
    public void ComputeDiff_WhenFixedDetailLimitIsExceeded_ShouldPreserveSkippedCharacterComparison()
    {
        var oldText = new string('a', 1001);
        var newText = oldText + "Z";
        var options = new DiffOptions { Mode = EDiffHighlightMode.Character, MaxCharacterDiffLength = 2000 };

        var lines = Compare(oldText, newText, options).Lines;

        lines.Select(line => line.Type).Should().Equal(EDiffLineType.Deleted, EDiffLineType.Added);
        lines.Should().OnlyContain(line => line.CharacterDiffs == null);
    }

    [Fact]
    public void Highlight_WhenBothDocumentsAreLarge_ShouldDistinguishSmallEditsFromBudgetExhaustion()
    {
        var before = string.Join('\n', Enumerable.Range(1, 10_000));
        var after = before.Replace("4567", "corrected", StringComparison.Ordinal);
        var result = Compare(before, after);
        Assert.Equal(2, result.Statistics.TotalChanges);
        Assert.Equal(9_999, result.Statistics.UnchangedLines);
        Assert.Equal("corrected", result.Lines.Single(line => line.NewLineNumber == 4567).NewContent);

        var different = string.Join('\n', Enumerable.Range(100_001, 10_000));
        Assert.IsType<DiffResult.TooLarge>(new DiffHighlightService().Highlight(before, different, cancellationToken: TestContext.Current.CancellationToken));
        Assert.IsType<DiffResult.TooLarge>(new DiffHighlightService().Highlight(new string('x', 2_000_001), "", cancellationToken: TestContext.Current.CancellationToken));
        Assert.IsType<DiffResult.TooLarge>(new DiffHighlightService().Highlight(new string('\n', 20_000), new string('\r', 20_000), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Highlight_WhenCharacterBudgetRunsOut_ShouldKeepAllLinesAndSideNumbers()
    {
        var before = string.Join('\n', Enumerable.Repeat(new string('a', 1000), 4));
        var after = string.Join('\n', Enumerable.Repeat(new string('b', 1000), 4));
        var result = Compare(before, after, new() { Mode = EDiffHighlightMode.Character });
        Assert.Equal(4, result.Statistics.TotalOldLines);
        Assert.Equal(4, result.Statistics.TotalNewLines);
        Assert.Contains(result.Lines, line => line.Type == EDiffLineType.Deleted && line.OldLineNumber == 4);
        Assert.Contains(result.Lines, line => line.Type == EDiffLineType.Added && line.NewLineNumber == 4);
    }

    [Fact]
    public void Highlight_WhenSupplementaryCharactersShareASurrogate_ShouldKeepWholeScalars()
    {
        AssertRanges(CharacterChanges("A😀B", "A😁B"),
            (EDiffLineType.Deleted, 1, 2, "😀"), (EDiffLineType.Added, 1, 2, "😁"));
    }

    [Fact]
    public async Task Highlight_WhenCanceled_ShouldPropagateCancellationInsteadOfReportingSizeOrEquality()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var service = new DiffHighlightService();
        Assert.Throws<OperationCanceledException>(() => service.Highlight("a", "b", cancellationToken: source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.HighlightAsync("a", "b", cancellationToken: source.Token));
    }

    [Fact]
    public void Highlight_WhenLinesRepeat_ShouldProduceAShortestScriptReconstructingBothDocuments()
    {
        var inputs = Enumerable.Range(1, 63).Select(i => Convert.ToString(i, 2)[1..].Select(c => c.ToString()).ToArray()).ToArray();
        foreach (var left in inputs)
        foreach (var right in inputs)
        {
            var comparison = Compare(string.Join('\n', left), string.Join('\n', right));
            Assert.Equal(left, comparison.Lines.Where(line => line.OldLineNumber != 0).Select(line => line.OldContent));
            Assert.Equal(right, comparison.Lines.Where(line => line.NewLineNumber != 0).Select(line => line.NewContent));
            var lcs = new int[left.Length + 1, right.Length + 1];
            for (var i = 0; i < left.Length; i++)
            for (var j = 0; j < right.Length; j++)
                lcs[i + 1, j + 1] = left[i] == right[j] ? lcs[i, j] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            Assert.Equal(lcs[left.Length, right.Length], comparison.Statistics.UnchangedLines);
        }
    }

    [Fact]
    public void Highlight_WhenSerializing_ShouldPreserveSourceAndEncodeHtml()
    {
        var result = Compare("", "<tag>\r\nline\r");
        Assert.Equal(3, result.Statistics.TotalNewLines);
        Assert.Contains("&lt;tag&gt;", result.HighlightedContent);
        Assert.DoesNotContain("<tag>", result.HighlightedContent);
        Assert.Same(result.HighlightedContent, result.HighlightedContent);
    }

    private static DiffResult.Completed Compare(string before, string after, DiffOptions? options = null)
        => Assert.IsType<DiffResult.Completed>(new DiffHighlightService().Highlight(before, after, options));

    private static IReadOnlyList<DiffCharacterRange> CharacterChanges(string before, string after)
        => DiffHighlightService.CharacterChanges(before, after, new MyersDiff(100_000, TestContext.Current.CancellationToken))!;

    private static void AssertRanges(IEnumerable<DiffCharacterRange> actual,
        params (EDiffLineType Type, int Start, int Length, string Content)[] expected)
    {
        actual.Select(range => (range.Type, range.Start, range.Length, range.Content)).Should().Equal(expected);
    }

    private static void AssertStatistics(DiffStatistics actual, int added, int deleted, int modified, int unchanged,
        int oldLines, int newLines)
    {
        actual.AddedLines.Should().Be(added);
        actual.DeletedLines.Should().Be(deleted);
        actual.ModifiedLines.Should().Be(modified);
        actual.UnchangedLines.Should().Be(unchanged);
        actual.TotalChanges.Should().Be(added + deleted + modified);
        actual.TotalOldLines.Should().Be(oldLines);
        actual.TotalNewLines.Should().Be(newLines);
    }
}
