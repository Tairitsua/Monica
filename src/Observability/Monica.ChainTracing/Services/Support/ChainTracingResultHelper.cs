using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.ChainTracing.Services.Support;

public static class ChainTracingResultHelper
{
    // Observers can see arbitrary pipeline results. Only the operation boundary enforces their contract.
    internal static bool IsSuccessfulForTrace(this IResultEnvelope result) =>
        result.Status is ResultStatus.Ok or ResultStatus.Created;

    /// <summary>
    /// Gets the effective response type name.
    /// </summary>
    /// <param name="type">The declared return type.</param>
    /// <returns>The innermost generic type name, or the type name itself.</returns>
    public static string GetResponseTypeName(Type type)
    {
        if (type.IsGenericType)
        {
            var genericArg = type.GenericTypeArguments.FirstOrDefault();
            while (genericArg?.IsGenericType == true)
            {
                genericArg = genericArg.GenericTypeArguments.FirstOrDefault();
            }
            return genericArg?.Name ?? type.Name;
        }
        return type.Name;
    }
}
