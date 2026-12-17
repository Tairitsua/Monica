using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.DependencyInjection.Models;
using Monica.Core.UI.Localization;

namespace Monica.Core.UI.UIDependencyInjection.Models;

internal static class DependencyInjectionPresentation
{
    public static readonly ServiceLifetime[] Lifetimes = [ServiceLifetime.Singleton, ServiceLifetime.Scoped, ServiceLifetime.Transient];
    public static readonly DependencyInjectionDescriptorImplementationKind[] Kinds =
        [DependencyInjectionDescriptorImplementationKind.Type, DependencyInjectionDescriptorImplementationKind.Factory, DependencyInjectionDescriptorImplementationKind.Instance];

    public static readonly (ServiceMarkers Value, string Url)[] MarkerFilters =
    [
        (ServiceMarkers.Standard, "standard"),
        (ServiceMarkers.Keyed, "keyed"),
        (ServiceMarkers.Multiple, "multiple"),
        (ServiceMarkers.DifferentImplementations, "differentImplementations"),
        (ServiceMarkers.MixedLifetimes, "mixedLifetimes")
    ];

    public static string Lifetime(IStringLocalizer<DependencyInjectionResource> l, ServiceLifetime lifetime) => lifetime switch
    {
        ServiceLifetime.Singleton => l["Workbench:Lifetimes:Singleton"],
        ServiceLifetime.Scoped => l["Workbench:Lifetimes:Scoped"],
        _ => l["Workbench:Lifetimes:Transient"]
    };

    public static string Kind(IStringLocalizer<DependencyInjectionResource> l, DependencyInjectionDescriptorImplementationKind kind) => kind switch
    {
        DependencyInjectionDescriptorImplementationKind.Type => l["Workbench:Kinds:Type"],
        DependencyInjectionDescriptorImplementationKind.Factory => l["Workbench:Kinds:Factory"],
        _ => l["Workbench:Kinds:Instance"]
    };

    public static string Implementation(IStringLocalizer<DependencyInjectionResource> l, DependencyInjectionDescriptorInfo descriptor)
        => descriptor.ImplementationTypeDisplayName ?? descriptor.FactoryDisplay ?? Kind(l, descriptor.ImplementationKind);
}
