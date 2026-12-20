using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Monica.Configuration.Models;
using Monica.Configuration.Services.Support;
using Monica.Core.Configuration;

namespace Monica.Configuration.Services;

/// <summary>Maps CLR member selectors onto the local descriptor, including aliases and keyed item paths.</summary>
internal sealed class ManagedOptionsEdit<T>(T value, ConfigurationDefinition definition,
    ConfigurationObjectNodeDescriptor root, LogicalPath prefix, OptionsRevision revision,
    List<ConfigurationMutationCommand> commands, string? stableKey = null) : IOptionsEdit<T>
{
    private HashSet<string>? _stagedItemPaths;

    public T Value { get; } = value;

    public void Set<TValue>(Expression<Func<T, TValue>> property, TValue value)
    {
        var (path, node, _) = Resolve(property);
        Stage(path, node, value);
    }

    public void Remove<TValue>(Expression<Func<T, TValue>> property)
    {
        var (path, _, _) = Resolve(property);
        StageRemoval(path);
    }

    public bool AddIfMissing<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, TItem item) where TItem : class =>
        Put(list, item, addOnly: true);

    public void UpsertItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, TItem item) where TItem : class =>
        Put(list, item, addOnly: false);

    private bool Put<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, TItem item, bool addOnly) where TItem : class
    {
        var (path, node, items, key) = Collection(list);
        var id = ItemKey(key, item);
        var existing = items.FirstOrDefault(entry => Matches(key, entry, id));
        var itemPath = path.Append(new ListItemKeySegment(existing is null ? id : ItemKey(key, existing)));
        // Configuration validation treats keyed list IDs as case-insensitive.
        _stagedItemPaths ??= new(StringComparer.OrdinalIgnoreCase);
        var first = _stagedItemPaths.Add(itemPath.ToCanonicalString());
        if (addOnly && (existing is not null || !first)) return false;
        Stage(itemPath, node, item);
        return true;
    }

    public void UpdateItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, string key,
        Action<IOptionsEdit<TItem>> edit) where TItem : class
    {
        var (path, node, items, property) = Collection(list);
        var current = items.FirstOrDefault(item => Matches(property, item, key))
            ?? throw new KeyNotFoundException($"No item with the requested key at '{path}'.");
        var itemPath = path.Append(new ListItemKeySegment(ItemKey(property, current)));
        edit(new ManagedOptionsEdit<TItem>(current, definition, node, itemPath, revision, commands, property.Name));
    }

    public void RemoveItem<TItem>(Expression<Func<T, IEnumerable<TItem>>> list, string key) where TItem : class
    {
        var (path, _, items, property) = Collection(list);
        var current = items.FirstOrDefault(item => Matches(property, item, key));
        if (current is not null) StageRemoval(path.Append(new ListItemKeySegment(ItemKey(property, current))));
    }

    private (LogicalPath Path, ConfigurationObjectNodeDescriptor Item, IEnumerable<TItem> Items, PropertyInfo Key)
        Collection<TItem>(Expression<Func<T, IEnumerable<TItem>>> list)
    {
        var (path, node, items) = Resolve(list);
        if (node.ListItem is not { } item || node.Schema.ListTemplate?.ItemKeyPropertyName is not { } name)
            throw new ArgumentException($"'{path}' requires an item marked with IsListItemKey.", nameof(list));
        var key = item.Properties.Single(property => property.Node.Schema.Name == name).Property;
        return (path, item, (IEnumerable<TItem>?)items ?? [], key);
    }

    private static bool Matches(PropertyInfo key, object item, string expected) =>
        string.Equals(ItemKey(key, item), expected, StringComparison.OrdinalIgnoreCase);

    private static string ItemKey(PropertyInfo key, object item)
    {
        var id = Convert.ToString(key.GetValue(item), CultureInfo.InvariantCulture);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id;
    }

    private (LogicalPath Path, ConfigurationObjectNodeDescriptor Node, object? Current) Resolve(LambdaExpression selector)
    {
        var properties = new Stack<PropertyInfo>();
        Expression? current = selector.Body;
        while (current is MemberExpression { Member: PropertyInfo property } member)
        {
            properties.Push(property);
            current = member.Expression;
        }
        if (properties.Count == 0 || current != selector.Parameters[0])
            throw new ArgumentException("Select a configuration property using a chain of property accesses.", nameof(selector));
        if (properties.Peek().Name == stableKey)
            throw new InvalidOperationException("Changing an item key requires removing and adding the item.");

        var path = prefix;
        var node = root;
        object? existing = Value;
        foreach (var property in properties)
        {
            var child = node.Properties.Single(entry => entry.Property.Name == property.Name);
            node = child.Node;
            path = path.Append(new PropertySegment(node.Schema.Name));
            existing = existing is null ? null : property.GetValue(existing);
        }
        return (path, node, existing);
    }

    private void Stage(LogicalPath path, ConfigurationObjectNodeDescriptor node, object? item) =>
        Add(path, ConfigurationMutationKind.Set, ConfigurationStoredValue.FromJson(
            ConfigurationObjectMaterializer.SnapshotFragment(definition, node, item, path)));

    private void StageRemoval(LogicalPath path) => Add(path, ConfigurationMutationKind.Remove, ConfigurationStoredValue.Null);

    private void Add(LogicalPath path, ConfigurationMutationKind kind, ConfigurationStoredValue stored) =>
        commands.Add(new ConfigurationMutationCommand
        {
            RequestId = Guid.CreateVersion7().ToString("D"),
            DefinitionKey = definition.DefinitionKey,
            LogicalPath = path,
            MutationKind = kind,
            Value = stored,
            ExpectedVersion = revision.Version,
            ExpectedRevision = revision.FileRevision
        });
}
