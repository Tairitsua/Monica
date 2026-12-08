using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;

namespace Monica.Testing.Hosting;

/// <summary>
/// Scopes the discoverable types of a shared test assembly without affecting production assembly discovery.
/// </summary>
public static class TestTypeDiscovery
{
    /// <summary>
    /// Selects types in an owned namespace and its descendants, except explicitly excluded namespace trees.
    /// </summary>
    public static Func<Type, bool> InNamespace(string rootNamespace, params string[] excludedNamespaces) =>
        type => IsInNamespace(type.Namespace, rootNamespace) &&
                !excludedNamespaces.Any(excluded => IsInNamespace(type.Namespace, excluded));

    /// <summary>
    /// Composes Monica with an explicit filter on the supplied test assembly's type snapshot.
    /// </summary>
    /// <remarks>
    /// The configuration callback still selects discovery assemblies. Only the named test assembly is filtered;
    /// other selected assemblies and assembly inventory are unchanged.
    /// </remarks>
    public static TBuilder AddMonicaWithTestDiscovery<TBuilder>(this TBuilder builder, Assembly testAssembly,
        Func<Type, bool> includeType, Action<IMonicaBuilder> configure)
        where TBuilder : IHostApplicationBuilder =>
        builder.AddMonica(monica =>
        {
            configure(monica);
            Restrict(builder, testAssembly, includeType);
        });

    internal static void Restrict(IHostApplicationBuilder builder, Assembly testAssembly, Func<Type, bool> includeType)
    {
        var application = builder.Properties.Values.OfType<MonicaApplication>().Single();
        var finder = application.TypeFinder;
        TypeFinderField(application) = new ScopedTypeFinder(finder, testAssembly, includeType);
    }

    private static bool IsInNamespace(string? name, string root) =>
        name == root || name?.StartsWith(root + ".", StringComparison.Ordinal) == true;

    // Test-only seam: the production composition owns its finder and has no replacement hook.
    // Install the wrapper on this application before registration, never on process-wide state.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_typeFinder")]
    private static extern ref ITypeFinder? TypeFinderField(MonicaApplication application);

    private sealed class ScopedTypeFinder(ITypeFinder inner, Assembly testAssembly, Func<Type, bool> includeType)
        : ITypeFinder
    {
        private readonly Lazy<IReadOnlyList<Type>> _types = new(() => Array.AsReadOnly(inner.GetTypes()
            .Where(type => type.Assembly != testAssembly || includeType(type)).ToArray()));

        public TypeFinderOptions Options => inner.Options;
        public IReadOnlyList<Assembly> GetAssemblies() => inner.GetAssemblies();
        public TypeFinderAssemblyAnalysis GetAssemblyAnalysis() => inner.GetAssemblyAnalysis();
        public IReadOnlyList<Type> GetTypes() => _types.Value;
    }
}
