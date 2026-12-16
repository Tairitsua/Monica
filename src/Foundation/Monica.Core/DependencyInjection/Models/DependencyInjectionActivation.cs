namespace Monica.Core.DependencyInjection.Models;

/// <summary>Describes the activation recorded for a finalized service descriptor.</summary>
public enum DependencyInjectionActivation
{
    /// <summary>The descriptor uses an implementation type or an existing instance.</summary>
    Direct,
    /// <summary>A conventional factory forwards to another exposure of the implementation.</summary>
    Forward,
    /// <summary>The descriptor uses a factory delegate other than conventional forwarding.</summary>
    Factory
}
