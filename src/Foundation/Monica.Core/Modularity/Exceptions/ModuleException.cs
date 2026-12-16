namespace Monica.Core.Modularity.Exceptions;

/// <summary>
/// Base exception class for all module-related exceptions in Monica.
/// </summary>
public class ModuleException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>
    /// Module type where the exception occurred.
    /// </summary>
    public Type? ModuleType { get; set; }
}
