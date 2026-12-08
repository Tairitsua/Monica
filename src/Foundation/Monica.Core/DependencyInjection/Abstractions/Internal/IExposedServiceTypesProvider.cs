using Monica.Core.TypeDiscovery.Models;

namespace Monica.Core.DependencyInjection.Abstractions.Internal;

internal interface IExposedServiceTypesProvider
{
    Type[] GetExposedServiceTypes(BusinessTypeShape targetShape);
}
