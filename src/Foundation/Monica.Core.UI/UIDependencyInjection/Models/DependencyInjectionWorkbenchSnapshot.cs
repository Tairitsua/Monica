using Monica.Core.DependencyInjection.Models;

namespace Monica.Core.UI.UIDependencyInjection.Models;

/// <summary>Filterable properties of a service identity. Any selected marker matches the identity.</summary>
[Flags]
public enum ServiceMarkers
{
    Standard = 1,
    Keyed = 2,
    Multiple = 4,
    DifferentImplementations = 8,
    MixedLifetimes = 16
}

/// <summary>A service type and key with its descriptors in collection order.</summary>
public sealed class ServiceIdentity(DependencyInjectionDescriptorInfo[] descriptors)
{
    public DependencyInjectionDescriptorInfo[] Descriptors { get; } = descriptors;

    /// <summary>Gets the last descriptor registered for this exact service type and key.</summary>
    public DependencyInjectionDescriptorInfo Last => Descriptors[^1];

    public int Index => Last.ServiceIdentityIndex;
    public string Type => Last.ServiceType;
    public string Display => Last.ServiceTypeDisplayName;
    public string? Key => Last.ServiceKey;

    /// <summary>Gets whether the descriptors differ in implementation kind, type, assembly, or factory signature.</summary>
    public bool HasDifferentImplementations => Markers.HasFlag(ServiceMarkers.DifferentImplementations);

    public bool MixedLifetimes => Markers.HasFlag(ServiceMarkers.MixedLifetimes);
    public ServiceMarkers Markers { get; } = GetMarkers(descriptors);

    private static ServiceMarkers GetMarkers(DependencyInjectionDescriptorInfo[] descriptors)
    {
        var first = descriptors[0];
        if (descriptors.Length == 1)
        {
            return first.IsKeyedService ? ServiceMarkers.Keyed : ServiceMarkers.Standard;
        }

        var implementation = ImplementationDetails(first);
        return ServiceMarkers.Multiple
            | (first.IsKeyedService ? ServiceMarkers.Keyed : 0)
            | (descriptors.Any(d => ImplementationDetails(d) != implementation) ? ServiceMarkers.DifferentImplementations : 0)
            | (descriptors.Any(d => d.Lifetime != first.Lifetime) ? ServiceMarkers.MixedLifetimes : 0);
    }

    private static (DependencyInjectionDescriptorImplementationKind Kind, string? Type, string? Assembly, string? Factory)
        ImplementationDetails(DependencyInjectionDescriptorInfo descriptor)
        => (descriptor.ImplementationKind, descriptor.ImplementationType, descriptor.ImplementationAssemblyName, descriptor.FactoryDisplay);
}

/// <summary>The registration overview and service registry derived from one captured diagnostics snapshot.</summary>
public sealed class DependencyInjectionWorkbenchSnapshot
{
    public DependencyInjectionWorkbenchSnapshot(DependencyInjectionDiagnosticsSnapshot raw)
    {
        Raw = raw;
        Descriptors = raw.Descriptors.OrderBy(d => d.Index).ToArray();
        Identities = Descriptors.GroupBy(d => d.ServiceIdentityIndex)
            .ToDictionary(g => g.Key, g => new ServiceIdentity(g.ToArray()));
    }

    public DependencyInjectionDiagnosticsSnapshot Raw { get; }
    public DependencyInjectionDescriptorInfo[] Descriptors { get; }
    public IReadOnlyDictionary<int, ServiceIdentity> Identities { get; }
}
