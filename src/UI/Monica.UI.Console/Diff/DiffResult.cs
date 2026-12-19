using Monica.UI.Diff.Internal;

namespace Monica.UI.Diff;

/// <summary>A complete comparison or an explicit refusal to produce partial evidence.</summary>
public abstract class DiffResult
{
    private DiffResult() { }

    /// <summary>The input size or line matching budget was exceeded. No statistics or export are available.</summary>
    public sealed class TooLarge : DiffResult
    {
        internal static readonly TooLarge Instance = new();
        private TooLarge() { }
    }

    /// <summary>Complete line evidence. Inline refinements may be skipped for expensive replacements.</summary>
    public sealed class Completed : DiffResult
    {
        private readonly Lazy<string> _output;

        internal Completed(IReadOnlyList<DiffLine> lines, DiffStatistics statistics, DiffOptions options, long processingTimeMs)
        {
            Lines = lines;
            Statistics = statistics;
            Options = options;
            ProcessingTimeMs = processingTimeMs;
            _output = new(() => options.OutputFormat switch
            {
                EDiffOutputFormat.Html => HtmlDiffRenderer.Render(lines),
                EDiffOutputFormat.Markdown => MarkdownDiffRenderer.Render(lines),
                EDiffOutputFormat.PlainText => PlainTextDiffRenderer.Render(lines),
                _ => throw new ArgumentOutOfRangeException(nameof(options.OutputFormat))
            });
        }

        /// <summary>All rows in document order.</summary>
        public IReadOnlyList<DiffLine> Lines { get; }
        /// <summary>Counts before presentation filters.</summary>
        public DiffStatistics Statistics { get; }
        /// <summary>Settings used for this comparison.</summary>
        public DiffOptions Options { get; }
        /// <summary>Comparison duration, excluding export and presentation.</summary>
        public long ProcessingTimeMs { get; }
        /// <summary>Whether any logical row changed.</summary>
        public bool HasChanges => Statistics.TotalChanges > 0;
        /// <summary>The selected serialized output, generated only on first access.</summary>
        public string HighlightedContent => _output.Value;
    }
}
