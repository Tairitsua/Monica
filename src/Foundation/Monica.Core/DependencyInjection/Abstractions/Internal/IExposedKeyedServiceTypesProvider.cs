using Monica.Core.DependencyInjection.Models.Internal;

namespace Monica.Core.DependencyInjection.Abstractions.Internal;

internal interface IExposedKeyedServiceTypesProvider
{
    ServiceIdentifier[] GetExposedServiceTypes();
}
