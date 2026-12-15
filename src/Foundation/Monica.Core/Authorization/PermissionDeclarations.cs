using Monica.Core.Authorization.Models;

namespace Monica.Core.Authorization;

/// <summary>Declares the operations owned by one module group during composition.</summary>
public sealed class PermissionGroupBuilder
{
    internal List<PermissionBuilder> Entries { get; } = [];

    internal PermissionGroupBuilder() { }

    /// <summary>Declares a read operation.</summary>
    public PermissionBuilder Read(string name, PermissionTraits traits = PermissionTraits.None)
        => Add(name, PermissionEffect.Read, traits);

    /// <summary>Declares an executable operation.</summary>
    public PermissionBuilder Execute(string name, PermissionTraits traits = PermissionTraits.None)
        => Add(name, PermissionEffect.Execute, traits);

    /// <summary>Declares a mutation.</summary>
    public PermissionBuilder Write(string name, PermissionTraits traits = PermissionTraits.None)
        => Add(name, PermissionEffect.Write, traits);

    private PermissionBuilder Add(string name, PermissionEffect effect, PermissionTraits traits)
    {
        var entry = new PermissionBuilder(name, effect, traits);
        Entries.Add(entry);
        return entry;
    }
}

/// <summary>Configures one declaration before it is frozen into the host's catalog.</summary>
public sealed class PermissionBuilder
{
    private readonly string _name;
    private readonly PermissionEffect _effect;
    private readonly PermissionTraits _traits;
    private Type? _resource;
    private PermissionResourceMode _mode;
    private string? _description;
    private Type? _localization;

    internal PermissionBuilder(string name, PermissionEffect effect, PermissionTraits traits)
        => (_name, _effect, _traits) = (name, effect, traits);

    /// <summary>Allows a host to require an instance of this type at the authoritative boundary.</summary>
    public PermissionBuilder SupportsResource<TResource>()
    {
        (_resource, _mode) = (typeof(TResource), PermissionResourceMode.Supported);
        return this;
    }

    /// <summary>Always requires a resource, even when the winning rule allows anonymous callers.</summary>
    public PermissionBuilder RequiresResource<TResource>()
    {
        (_resource, _mode) = (typeof(TResource), PermissionResourceMode.Required);
        return this;
    }

    /// <summary>Associates a localization key and its optional owning resource.</summary>
    public PermissionBuilder WithDescription(string key, Type? localizationResourceType = null)
    {
        (_description, _localization) = (key, localizationResourceType);
        return this;
    }

    internal PermissionDefinition Build(string group, PermissionScope scope, Type? owner)
        => new(_name, group, scope, _effect, _traits, _resource, _mode, _description, _localization, owner);
}
