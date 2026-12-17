namespace Monica.Core.DependencyInjection.Models.Internal;

internal readonly record struct ServiceIdentifier(object? ServiceKey, Type ServiceType)
{
    internal ServiceIdentifier(Type serviceType) : this(null, serviceType) { }
}
