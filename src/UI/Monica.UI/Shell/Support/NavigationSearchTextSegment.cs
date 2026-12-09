namespace Monica.UI.Shell.Support;

/// <summary>
/// Represents one plain or query-matched span of display text produced by <see cref="NavigationSearchMatcher"/>.
/// </summary>
/// <param name="Text">The original text slice preserving source casing and punctuation.</param>
/// <param name="Highlighted">Whether this slice matched a term in the current search query.</param>
internal readonly record struct NavigationSearchTextSegment(string Text, bool Highlighted);
