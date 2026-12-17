using Microsoft.Extensions.DependencyInjection;
using Monica.Core.DependencyInjection.Models;
using Monica.Core.DependencyInjection.Models.Internal;
using Monica.Core.Diagnostics;

namespace Monica.Core.DependencyInjection.Services;

/// <summary>Materializes the final native descriptor list on the first authorized inspection.</summary>
internal sealed class DependencyInjectionDiagnosticsService(IServiceCollection services)
{
    internal DependencyInjectionDiagnosticsSnapshot Snapshot { get; } = Capture(services);

    private static DependencyInjectionDiagnosticsSnapshot Capture(IServiceCollection services)
    {
        var descriptors = new DependencyInjectionDescriptorInfo[services.Count];
        var identities = new Dictionary<ServiceIdentifier, int>();
        for (var index = 0; index < services.Count; index++)
        {
            var descriptor = services[index];
            var identity = new ServiceIdentifier(descriptor.ServiceKey, descriptor.ServiceType);
            identities.TryAdd(identity, index);
            descriptors[index] = Describe(descriptor, index, identities[identity]);
        }

        return new DependencyInjectionDiagnosticsSnapshot
        {
            CapturedAt = DateTimeOffset.UtcNow,
            Descriptors = descriptors,
            TotalDescriptorCount = descriptors.Length,
            KeyedDescriptorCount = descriptors.Count(item => item.IsKeyedService),
            FactoryDescriptorCount = descriptors.Count(item => item.ImplementationKind == DependencyInjectionDescriptorImplementationKind.Factory),
            InstanceDescriptorCount = descriptors.Count(item => item.ImplementationKind == DependencyInjectionDescriptorImplementationKind.Instance)
        };
    }

    private static DependencyInjectionDescriptorInfo Describe(ServiceDescriptor descriptor, int index, int identityIndex)
    {
        var keyed = descriptor.IsKeyedService;
        var instance = keyed ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance;
        Delegate? factory = keyed ? descriptor.KeyedImplementationFactory : descriptor.ImplementationFactory;
        var implementation = (keyed ? descriptor.KeyedImplementationType : descriptor.ImplementationType)
            ?? instance?.GetType();
        if (factory is not null && factory.Method.ReturnType != typeof(object))
            implementation = factory.Method.ReturnType;

        return new DependencyInjectionDescriptorInfo
        {
            Index = index,
            ServiceIdentityIndex = identityIndex,
            ServiceType = descriptor.ServiceType.GetCleanFullName(),
            ServiceTypeDisplayName = descriptor.ServiceType.GetCleanName(),
            ServiceAssemblyName = descriptor.ServiceType.Assembly.GetName().Name,
            Lifetime = descriptor.Lifetime,
            IsKeyedService = keyed,
            ServiceKey = descriptor.ServiceKey?.ToString(),
            ImplementationKind = instance is not null ? DependencyInjectionDescriptorImplementationKind.Instance
                : factory is not null ? DependencyInjectionDescriptorImplementationKind.Factory
                : DependencyInjectionDescriptorImplementationKind.Type,
            ImplementationType = implementation?.GetCleanFullName(),
            ImplementationTypeDisplayName = implementation?.GetCleanName(),
            ImplementationAssemblyName = implementation?.Assembly.GetName().Name,
            FactoryDisplay = factory is null ? null : factory.Method.DeclaringType is { } owner
                ? $"{owner.GetCleanFullName()}.{factory.Method.Name}()" : $"{factory.Method.Name}()",
            IsOpenGeneric = descriptor.ServiceType.IsGenericTypeDefinition || implementation?.IsGenericTypeDefinition == true
        };
    }
}
