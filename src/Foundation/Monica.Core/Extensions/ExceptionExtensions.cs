using System.Runtime.ExceptionServices;
using System.Text;

namespace Monica.Core.Extensions;

public static class ExceptionExtensions
{
    /// <summary>
    /// Joins the type name and message of each exception from the root to the innermost cause.
    /// </summary>
    /// <param name="e">The root exception.</param>
    /// <returns>A flattened exception message string.</returns>
    public static string GetMessageRecursively(this Exception e)
    {
        var sb = new StringBuilder();
        for (var current = e; current != null; current = current.InnerException)
        {
            if (sb.Length != 0) sb.Append(';');
            sb.Append($"{current.GetType().Name}:{current.Message}");
        }
        return sb.ToString();
    }
    
    /// <summary>
    /// Uses <see cref="ExceptionDispatchInfo.Capture"/> method to re-throws exception
    /// while preserving stack trace.
    /// </summary>
    /// <param name="exception">Exception to be re-thrown</param>
    public static void ReThrow(this Exception exception)
    {
        ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
