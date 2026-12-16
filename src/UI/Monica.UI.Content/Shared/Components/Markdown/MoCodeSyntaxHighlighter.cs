namespace Monica.UI.Shared.Components.Markdown;

internal enum MoCodeTokenKind
{
    Text, Keyword, Type, Function, Number, String, Comment, Meta
}

internal readonly record struct MoCodeToken(MoCodeTokenKind Kind, int Start, int Length);

/// <summary>Best-effort, lossless lexical highlighting. Token ranges always refer to the original source.</summary>
internal static class MoCodeSyntaxHighlighter
{
    private enum Syntax { Plain, CSharp, Json, Xml, Css, JavaScript, Sql, Shell, PowerShell, Yaml, Diff }

    private static readonly HashSet<string> CSHARP_KEYWORDS = Words("abstract as async await base break case catch checked class const continue default delegate do else enum event explicit extern false finally fixed for foreach from get global goto if implicit in init interface internal is join let lock namespace new not null operator or out override params partial private protected public readonly record ref required return sealed select set sizeof stackalloc static struct switch this throw true try typeof unchecked unsafe using var virtual volatile when where while with yield");
    private static readonly HashSet<string> CSHARP_TYPES = Words("bool byte char decimal double dynamic float int long nint nuint object sbyte short string uint ulong ushort void");
    private static readonly HashSet<string> JS_KEYWORDS = Words("abstract as async await break case catch class const continue debugger declare default delete do else enum export extends false finally for from function get if implements import in instanceof interface let new null of package private protected public readonly return set static super switch this throw true try type typeof undefined var void while with yield");
    private static readonly HashSet<string> JS_TYPES = Words("any bigint boolean never number object string symbol unknown");
    private static readonly HashSet<string> SQL_KEYWORDS = Words("add all alter and any as asc begin between by case check commit constraint create cross declare default delete desc distinct drop else end except exists foreign from full group having in index inner insert into is join left like limit not null offset on or order outer primary references right rollback select set table then top transaction truncate union unique update values view when where with", ignoreCase: true);
    private static readonly HashSet<string> SQL_TYPES = Words("bigint bit boolean char date datetime decimal float int integer json numeric real smallint text time timestamp uuid varchar nvarchar", ignoreCase: true);
    private static readonly HashSet<string> SHELL_KEYWORDS = Words("case do done elif else esac export fi for function if in local readonly return set then time until while");
    private static readonly HashSet<string> PS_KEYWORDS = Words("begin break catch class continue do else elseif end exit filter finally for foreach function if in param process return switch throw trap try until using while workflow", ignoreCase: true);
    private static readonly HashSet<string> DATA_KEYWORDS = Words("true false null yes no on off", ignoreCase: true);

    internal static IReadOnlyList<MoCodeToken> Tokenize(string source, string? language)
    {
        if (source.Length == 0) return [];
        var syntax = GetSyntax(language);
        if (syntax == Syntax.Plain) return [new(MoCodeTokenKind.Text, 0, source.Length)];

        var tokens = new List<MoCodeToken>();
        if (syntax == Syntax.Diff)
        {
            TokenizeDiff(source, tokens);
            return tokens;
        }

        var inTag = false;
        var wordIsTagName = false;
        for (var index = 0; index < source.Length;)
        {
            var start = index;
            var rest = source.AsSpan(index);
            var current = source[index];
            var kind = MoCodeTokenKind.Text;

            if (syntax == Syntax.Xml)
            {
                if (rest.StartsWith("<!--"))
                {
                    index = Until(source, index + 4, "-->");
                    kind = MoCodeTokenKind.Comment;
                }
                else if (!inTag && (rest.StartsWith("<?") || rest.StartsWith("<!")))
                {
                    index = Until(source, index + 2, rest[1] == '?' ? "?>" : ">");
                    kind = MoCodeTokenKind.Meta;
                }
                else if (current == '<')
                {
                    index++;
                    if (index < source.Length && source[index] == '/') index++;
                    inTag = wordIsTagName = true;
                    kind = MoCodeTokenKind.Meta;
                }
                else if (inTag && current == '>')
                {
                    index++;
                    inTag = false;
                    kind = MoCodeTokenKind.Meta;
                }
                else if (inTag && current is '"' or '\'')
                {
                    index = ReadString(source, index, current, syntax);
                    kind = MoCodeTokenKind.String;
                }
                else if (inTag && IsWordStart(current))
                {
                    index = ReadWord(source, index, syntax);
                    kind = wordIsTagName ? MoCodeTokenKind.Type : MoCodeTokenKind.Function;
                    wordIsTagName = false;
                }
                else
                {
                    index++;
                }
            }
            else if (rest.StartsWith("//") && syntax is Syntax.CSharp or Syntax.JavaScript or Syntax.Css
                || rest.StartsWith("--") && syntax == Syntax.Sql
                || current == '#' && syntax is Syntax.Shell or Syntax.PowerShell or Syntax.Yaml)
            {
                index = LineEnd(source, index);
                kind = rest.StartsWith("#!") ? MoCodeTokenKind.Meta : MoCodeTokenKind.Comment;
            }
            else if (rest.StartsWith("/*") && syntax is Syntax.CSharp or Syntax.JavaScript or Syntax.Css or Syntax.Sql
                || rest.StartsWith("<#") && syntax == Syntax.PowerShell)
            {
                index = Until(source, index + 2, syntax == Syntax.PowerShell ? "#>" : "*/");
                kind = MoCodeTokenKind.Comment;
            }
            else if (current == '#' && syntax == Syntax.CSharp)
            {
                index = LineEnd(source, index);
                kind = MoCodeTokenKind.Meta;
            }
            else if (current is '"' or '\'' || current == '`' && syntax is Syntax.JavaScript or Syntax.Shell)
            {
                index = ReadString(source, index, current, syntax);
                kind = syntax == Syntax.Json && NextNonSpace(source, index) == ':' ? MoCodeTokenKind.Type : MoCodeTokenKind.String;
            }
            else if (syntax == Syntax.CSharp && rest.StartsWith("@\""))
            {
                index = ReadString(source, index + 1, '"', syntax, verbatim: true);
                kind = MoCodeTokenKind.String;
            }
            else if (char.IsAsciiDigit(current))
            {
                index = ReadNumber(source, index);
                kind = MoCodeTokenKind.Number;
            }
            else if (syntax == Syntax.Css && current is '@' or '#' || current == '$' && syntax is Syntax.Shell or Syntax.PowerShell or Syntax.Css
                || syntax == Syntax.PowerShell && current == '-' && rest.Length > 1 && IsWordStart(rest[1]))
            {
                index = ReadWord(source, index + 1, syntax);
                kind = MoCodeTokenKind.Meta;
            }
            else if (IsWordStart(current))
            {
                index = ReadWord(source, index, syntax);
                kind = ClassifyWord(source.AsSpan(start, index - start), NextNonSpace(source, index), syntax);
            }
            else
            {
                index++;
            }

            AddToken(tokens, kind, start, index - start);
        }

        return tokens;
    }

    private static Syntax GetSyntax(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "cs" or "csharp" => Syntax.CSharp,
        "json" => Syntax.Json,
        "xml" or "html" or "svg" => Syntax.Xml,
        "css" or "scss" => Syntax.Css,
        "js" or "javascript" or "ts" or "typescript" => Syntax.JavaScript,
        "sql" => Syntax.Sql,
        "bash" or "sh" or "shell" => Syntax.Shell,
        "powershell" or "ps1" => Syntax.PowerShell,
        "yaml" or "yml" => Syntax.Yaml,
        "diff" => Syntax.Diff,
        _ => Syntax.Plain
    };

    private static HashSet<string> Words(string words, bool ignoreCase = false)
        => new(words.Split(' '), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static bool Contains(HashSet<string> words, ReadOnlySpan<char> word)
        => words.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private static int ReadWord(string source, int index, Syntax syntax)
    {
        while (index < source.Length)
        {
            var c = source[index];
            if (!char.IsLetterOrDigit(c) && c != '_'
                && !(c == '-' && syntax is Syntax.Xml or Syntax.Css or Syntax.Shell or Syntax.PowerShell or Syntax.Yaml)
                && !(c == ':' && syntax == Syntax.Xml)
                && !(c == '.' && syntax == Syntax.Xml))
                break;
            index++;
        }
        return index;
    }

    private static MoCodeTokenKind ClassifyWord(ReadOnlySpan<char> word, char next, Syntax syntax)
    {
        var keywords = syntax switch
        {
            Syntax.CSharp => CSHARP_KEYWORDS,
            Syntax.JavaScript => JS_KEYWORDS,
            Syntax.Sql => SQL_KEYWORDS,
            Syntax.Shell => SHELL_KEYWORDS,
            Syntax.PowerShell => PS_KEYWORDS,
            Syntax.Json or Syntax.Yaml => DATA_KEYWORDS,
            _ => null
        };

        if (keywords is not null && Contains(keywords, word)) return MoCodeTokenKind.Keyword;

        var types = syntax switch
        {
            Syntax.CSharp => CSHARP_TYPES,
            Syntax.JavaScript => JS_TYPES,
            Syntax.Sql => SQL_TYPES,
            _ => null
        };
        if (types is not null && Contains(types, word)) return MoCodeTokenKind.Type;
        if (syntax is Syntax.Yaml or Syntax.Css && next == ':') return MoCodeTokenKind.Type;
        if (syntax is Syntax.CSharp or Syntax.JavaScript or Syntax.Sql or Syntax.Css && next == '(')
            return MoCodeTokenKind.Function;
        if (syntax == Syntax.PowerShell && word.Contains('-')) return MoCodeTokenKind.Function;
        if (syntax is Syntax.CSharp or Syntax.JavaScript && char.IsUpper(word[0])) return MoCodeTokenKind.Type;
        return MoCodeTokenKind.Text;
    }

    private static int ReadString(string source, int index, char quote, Syntax syntax, bool verbatim = false)
    {
        if (syntax == Syntax.CSharp && quote == '"' && source.AsSpan(index).StartsWith("\"\"\""))
        {
            var count = 3;
            while (index + count < source.Length && source[index + count] == '"') count++;
            return Until(source, index + count, new string('"', count));
        }

        for (var i = index + 1; i < source.Length; i++)
        {
            if (!verbatim && syntax != Syntax.Xml && source[i] == '\\' && i + 1 < source.Length)
            {
                i++;
                continue;
            }
            if (source[i] != quote) continue;
            if ((verbatim || syntax is Syntax.Sql or Syntax.Yaml or Syntax.PowerShell)
                && i + 1 < source.Length && source[i + 1] == quote)
            {
                i++;
                continue;
            }
            return i + 1;
        }
        return source.Length;
    }

    private static int ReadNumber(string source, int index)
    {
        var i = index;
        if (source.AsSpan(i).StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || source.AsSpan(i).StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            i += 2;
            while (i < source.Length && (char.IsAsciiHexDigit(source[i]) || source[i] == '_')) i++;
            return i;
        }
        while (i < source.Length && (char.IsAsciiDigit(source[i]) || source[i] == '_')) i++;
        if (i + 1 < source.Length && source[i] == '.' && char.IsAsciiDigit(source[i + 1]))
        {
            i++;
            while (i < source.Length && (char.IsAsciiDigit(source[i]) || source[i] == '_')) i++;
        }
        if (i < source.Length && source[i] is 'e' or 'E')
        {
            i++;
            if (i < source.Length && source[i] is '+' or '-') i++;
            while (i < source.Length && char.IsAsciiDigit(source[i])) i++;
        }
        return i;
    }

    private static char NextNonSpace(string source, int index)
    {
        while (index < source.Length && char.IsWhiteSpace(source[index])) index++;
        return index < source.Length ? source[index] : '\0';
    }

    private static int Until(string source, int start, string end)
    {
        var index = source.IndexOf(end, start, StringComparison.Ordinal);
        return index < 0 ? source.Length : index + end.Length;
    }

    private static int LineEnd(string source, int index)
    {
        while (index < source.Length && source[index] is not ('\r' or '\n')) index++;
        return index;
    }

    private static void TokenizeDiff(string source, List<MoCodeToken> tokens)
    {
        for (var index = 0; index < source.Length;)
        {
            var start = index;
            var end = LineEnd(source, index);
            var line = source.AsSpan(start, end - start);
            var kind = line.StartsWith("@@") || line.StartsWith("diff ") || line.StartsWith("index ")
                || line.StartsWith("+++ ") || line.StartsWith("--- ") ? MoCodeTokenKind.Meta
                : line.StartsWith("+") ? MoCodeTokenKind.String
                : line.StartsWith("-") ? MoCodeTokenKind.Keyword
                : MoCodeTokenKind.Text;
            index = end;
            if (index < source.Length && source[index] == '\r') index++;
            if (index < source.Length && source[index] == '\n') index++;
            AddToken(tokens, kind, start, index - start);
        }
    }

    private static void AddToken(List<MoCodeToken> tokens, MoCodeTokenKind kind, int start, int length)
    {
        if (tokens.Count > 0 && tokens[^1].Kind == kind)
        {
            var previous = tokens[^1];
            tokens[^1] = previous with { Length = previous.Length + length };
        }
        else
        {
            tokens.Add(new(kind, start, length));
        }
    }
}
