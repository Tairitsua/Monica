using System.Reflection;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.Modularity.Abstractions;

namespace Monica.Core.Configuration;

/// <summary>Host-local declarations of configuration types owned by active framework modules.</summary>
public static class ManagedOptionsRegistration
{
    private sealed class Declarations : HashSet<Type> { }

    /// <summary>
    /// Declares an explicitly selected Managed type during ConfigureServices. Mark module-only types
    /// with ExcludeFromBusinessTypeDiscovery to avoid activation through ordinary assembly discovery.
    /// The host must supply an editor for the declared type.
    /// </summary>
    public static void DeclareManagedSettings<T>(this IMonicaCompositionContext context) where T : class
    {
        if (typeof(T).GetCustomAttribute<ConfigurationAttribute>()?.Kind != ConfigurationKind.Managed)
            throw new InvalidOperationException($"{typeof(T)} must declare a Managed configuration.");
        if (!context.Composition.GetOrAdd(static () => new Declarations()).Add(typeof(T))) return;

        context.Composition.OnServicesFinalized(static _ => { }, services =>
        {
            if (!services.Any(descriptor => !descriptor.IsKeyedService &&
                    (descriptor.ServiceType == typeof(IOptionsEditor<T>) || descriptor.ServiceType == typeof(IOptionsEditor<>))))
                throw new InvalidOperationException(
                    $"Managed editing for '{typeof(T)}' requires AddConfiguration with a write target or an IOptionsEditor implementation.");
        });
    }

    /// <summary>Returns the active module declarations for this host during configuration discovery.</summary>
    public static IReadOnlyCollection<Type> GetDeclaredManagedSettings(this IMonicaCompositionContext context) =>
        context.Composition.GetOrAdd(static () => new Declarations());
}
