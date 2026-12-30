namespace Monica.Core.Skills.Annotations;

/// <summary>
/// Groups explicitly marked tools on a DI service under a stable name. Only registered services
/// participate. The runtime resolves the service inside each invocation's scope.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SkillSourceAttribute(string name) : Attribute
{
    /// <summary>Stable prefix for the source's tool identifiers.</summary>
    public string Name { get; } = name;
}
