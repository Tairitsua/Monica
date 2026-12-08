using Monica.WebApi.ModelQuery.Models;

namespace Monica.WebApi.ModelQuery.Abstractions;

internal interface IModelQueryExpressionGenerator
{
    /// <summary>
    /// Generates the expression for a single field condition.
    /// </summary>
    /// <param name="token">The field token.</param>
    /// <param name="num">The index of the field within the expression.</param>
    /// <param name="totalParamCount">The number of field parameters that precede the supplement parameters.</param>
    /// <param name="supplementParamObjects">
    /// The supplement parameter list shared by every token of the expression. Values produced for this token
    /// are appended in generation order, so the supplement parameter at position <c>i</c> is referenced as
    /// <c>@(totalParamCount + i)</c>. Earlier tokens may already have appended values.
    /// </param>
    /// <remarks>https://dynamic-linq.net/expression-language#calling-method-and-constructor</remarks>
    /// <returns>The generated token expression.</returns>
    string GenerateTokenExpression(FieldToken token, int num, int totalParamCount, List<object> supplementParamObjects);

}
