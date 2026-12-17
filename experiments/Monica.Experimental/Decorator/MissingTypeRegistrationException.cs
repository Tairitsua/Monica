using Monica.Core.Diagnostics;
namespace Monica.Experimental.Decorator;

public class MissingTypeRegistrationException(Type serviceType)
    : InvalidOperationException($"Could not find any registered services for type '{serviceType.GetCleanFullName()}'.")
{
    public Type ServiceType { get; } = serviceType;
}
