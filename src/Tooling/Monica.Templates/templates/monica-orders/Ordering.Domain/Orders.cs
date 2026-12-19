using System.Collections.Concurrent;
using Monica.ApplicationModel.Annotations;

[assembly: ApplicationDomain("Ordering")]

namespace Ordering.Domain;

/// <summary>An accepted order in this process.</summary>
public sealed record Order(Guid Id, string Sku, int Quantity);

/// <summary>Shares orders across requests until the host stops.</summary>
public sealed class OrderStore
{
    private readonly ConcurrentDictionary<Guid, Order> _items = new();

    /// <summary>Records a validated order and returns its new identifier.</summary>
    public Guid Create(string sku, int quantity)
    {
        var id = Guid.NewGuid();
        _items[id] = new Order(id, sku, quantity);
        return id;
    }

    /// <summary>Returns the order, or null for an unknown identifier.</summary>
    public Order? Find(Guid id) => _items.GetValueOrDefault(id);
}
