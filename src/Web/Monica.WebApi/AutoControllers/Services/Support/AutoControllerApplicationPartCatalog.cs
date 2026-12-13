using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Monica.WebApi.AutoControllers.Services.Support;

/// <summary>
/// Stores the controller types that AutoControllers should expose through MVC application parts.
/// This state is owned by the module instance so direct registration and transitive registration
/// share the same runtime behavior.
/// </summary>
public sealed class AutoControllerApplicationPartCatalog
{
    private readonly HashSet<Type> _applicationPartTypes = [];

    /// <summary>Collects a controller type once during discovery, returning false for duplicates.</summary>
    public bool Add(Type type)
    {
        return _applicationPartTypes.Add(type);
    }

    /// <summary>Appends this module's discovered types after AutoControllers establishes the host's MVC parts.</summary>
    /// <remarks>Call once in PostConfigureServices. Existing service activation policies take precedence.</remarks>
    public void AddTo(IMvcBuilder builder)
    {
        foreach (var type in _applicationPartTypes)
            builder.Services.TryAddTransient(type);

        builder.PartManager.ApplicationParts.Add(new TypeCollectionApplicationPart(_applicationPartTypes));
    }
}
