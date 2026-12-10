using System.Linq.Expressions;
using Monica.WebApi.ModelQuery.Exceptions;
using Monica.WebApi.ModelQuery.Models;

namespace Monica.WebApi.ModelQuery.Services;

internal sealed class ModelQueryFilterParser(TokenizerContext context)
{
    private int _position;
    private int _tokenIndex;

    public FilterNode Parse()
    {
        var root = ParseOr();
        SkipWhitespace();
        if (_position != context.OriginExpression.Length || _tokenIndex != context.Tokens.Count)
            throw InvalidSyntax();
        return root;
    }

    private FilterNode ParseOr()
    {
        var node = ParseAnd();
        while (Consume("||") || ConsumeWord("orelse") || ConsumeWord("or"))
            node = new FilterBinaryNode(ExpressionType.OrElse, node, ParseAnd());
        return node;
    }

    private FilterNode ParseAnd()
    {
        var node = ParseBitwise();
        while (Consume("&&") || ConsumeWord("andalso") || ConsumeWord("and"))
            node = new FilterBinaryNode(ExpressionType.AndAlso, node, ParseBitwise());
        return node;
    }

    private FilterNode ParseBitwise()
    {
        var node = ParseUnary();
        // The two legacy single-character operators share one left-associative precedence level.
        while (true)
        {
            if (ConsumeSingle('&')) node = new FilterBinaryNode(ExpressionType.And, node, ParseUnary());
            else if (ConsumeSingle('|')) node = new FilterBinaryNode(ExpressionType.Or, node, ParseUnary());
            else return node;
        }
    }

    private FilterNode ParseUnary()
    {
        SkipWhitespace();
        if (AtFieldToken)
        {
            var token = context.Tokens[_tokenIndex++];
            _position = token.End + 1;
            return new FilterConditionNode(token);
        }

        if (Consume("!") || ConsumeWord("not")) return new FilterNotNode(ParseUnary());
        if (Consume("("))
        {
            var node = ParseOr();
            if (!Consume(")")) throw InvalidSyntax();
            return node;
        }

        throw InvalidSyntax();
    }

    private bool AtFieldToken => _tokenIndex < context.Tokens.Count && context.Tokens[_tokenIndex].Start == _position;

    private void SkipWhitespace()
    {
        while (_position < context.OriginExpression.Length && char.IsWhiteSpace(context.OriginExpression[_position]))
            _position++;
    }

    private bool Consume(string value)
    {
        SkipWhitespace();
        if (AtFieldToken || !context.OriginExpression.AsSpan(_position).StartsWith(value, StringComparison.Ordinal))
            return false;
        _position += value.Length;
        return true;
    }

    private bool ConsumeSingle(char value)
    {
        SkipWhitespace();
        var text = context.OriginExpression;
        if (AtFieldToken || _position >= text.Length || text[_position] != value ||
            (_position + 1 < text.Length && text[_position + 1] == value))
            return false;
        _position++;
        return true;
    }

    private bool ConsumeWord(string value)
    {
        SkipWhitespace();
        var text = context.OriginExpression;
        if (AtFieldToken || !text.AsSpan(_position).StartsWith(value, StringComparison.OrdinalIgnoreCase)) return false;
        var end = _position + value.Length;
        if (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) return false;
        _position = end;
        return true;
    }

    private ModelQueryNormalizationException InvalidSyntax() => new("The model query filter syntax is invalid.",
        $"Expected field conditions joined by logical operators near position {_position}.");
}
