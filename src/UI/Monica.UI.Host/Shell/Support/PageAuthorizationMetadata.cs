using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;

namespace Monica.UI.Shell.Support;

/// <summary>Shared inherited attributes only. Policies, requirements and caller decisions are resolved at access time.</summary>
internal sealed class PageAuthorizationMetadata
{
    private static readonly ConcurrentDictionary<Type, PageAuthorizationMetadata> Cache = new();

    internal static PageAuthorizationMetadata For(Type componentType) =>
        Cache.GetOrAdd(componentType, static type => new PageAuthorizationMetadata(type.GetCustomAttributes(inherit: true)));

    private PageAuthorizationMetadata(object[] attributes)
    {
        AllowsAnonymous = attributes.OfType<IAllowAnonymous>().Any();
        Authorize = attributes.OfType<IAuthorizeData>().ToArray();
        Requirements = attributes.OfType<IAuthorizationRequirementData>().ToArray();
    }

    internal bool AllowsAnonymous { get; }
    internal IAuthorizeData[] Authorize { get; }
    internal IAuthorizationRequirementData[] Requirements { get; }
}
