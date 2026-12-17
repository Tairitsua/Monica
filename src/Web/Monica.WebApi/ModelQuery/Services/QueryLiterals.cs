using System.Text;

namespace Monica.WebApi.ModelQuery.Services;

internal static class QueryLiterals
{
    private static readonly Dictionary<string, string> Punctuation =
        new()
        {
            {"；", ";"}, {"。", "."}, {"：", ":"}, {"，", ","}, {"？", "?"}, {"！", "!"}, {"“", "\""}, {"”", "\""},
            {"（", "("}, {"）", ")"}, {"【", "["}, {"】", "]"}, {"《", "<"}, {"》", ">"}, {"…", "..."}, {"—", "-"},
            {"￥", "$"}, {"、", "\\"}, {"～", "~"}
        };
    private static readonly Dictionary<string, bool> Booleans = new(StringComparer.OrdinalIgnoreCase)
    {
        {"yes", true}, {"no", false}, {"1", true}, {"0", false}, {"是", true}, {"否", false}, {"对", true},
        {"错", false}, {"不对", false}, {"on", true}, {"off", false}, {"非", false},{"not", false},
        {"none", false},{"true", true},{"false", false},{"正确", true},{"错误", false},{"open", true},{"close", false},
        {"disable", false},{"enable", true},{"启动", true},{"关闭", false},{"启用", true},{"开", true},{"关", false},
        {"开启", true},{"打开", true},{"t", true},{"f", false}
    };

    public static bool TryParseBoolean(string text, out bool value) => Booleans.TryGetValue(text.Trim(), out value);

    public static string NormalizePunctuation(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Punctuation.Keys.Any(key => text.Contains(key, StringComparison.Ordinal)))
            return text;
        var result = new StringBuilder(text);
        foreach (var (source, replacement) in Punctuation) result.Replace(source, replacement);
        return result.ToString();
    }
}
