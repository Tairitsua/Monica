using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Monica.Repository.Entity.Abstractions;

namespace Monica.Repository.Persistence.Services.Support;

internal sealed class ExtraPropertyDictionaryValueComparer() : ValueComparer<ExtraPropertyDictionary>(
    (left, right) => SameFields(left, right),
    fields => FieldHash(fields),
    fields => CopyFields(fields))
{
    // Keep scalar snapshots cheap. Mutable objects and arrays need a detached representation
    // so DetectChanges can observe in-place edits, including edits made after the first save.
    private static object? Freeze(object? value) => value switch
    {
        null or string or bool or char or Guid or DateTime or DateTimeOffset or decimal or Enum => value,
        JsonElement json => json.Clone(),
        _ when value.GetType().IsPrimitive => value,
        _ => JsonSerializer.SerializeToElement(value)
    };

    private static ExtraPropertyDictionary CopyFields(ExtraPropertyDictionary fields)
    {
        var snapshot = new ExtraPropertyDictionary();
        foreach (var (name, value) in fields) snapshot.Add(name, Freeze(value));
        return snapshot;
    }

    private static bool SameFields(ExtraPropertyDictionary? left, ExtraPropertyDictionary? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Count != right.Count) return false;

        foreach (var (name, value) in left)
        {
            if (!right.TryGetValue(name, out var other)) return false;
            if (Freeze(value) is JsonElement json)
            {
                if (Freeze(other) is not JsonElement element || !JsonElement.DeepEquals(json, element)) return false;
            }
            else if (!object.Equals(value, other)) return false;
        }

        return true;
    }

    private static int FieldHash(ExtraPropertyDictionary fields)
    {
        var hash = 0;
        foreach (var (name, value) in fields)
        {
            // Object property order is insignificant for both the bag and any nested JSON.
            var frozen = Freeze(value);
            hash ^= HashCode.Combine(name, frozen is JsonElement json ? json.ValueKind : frozen);
        }

        return hash;
    }
}
