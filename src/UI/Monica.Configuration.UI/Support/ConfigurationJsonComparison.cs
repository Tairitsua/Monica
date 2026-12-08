using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.UI.UIDiffHighlight.Models;

namespace Monica.Configuration.UI.Support;

internal sealed record ConfigurationJsonComparison(string Original, string Updated, IReadOnlyList<ConfigurationJsonComparison.Change> Changes)
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Default)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly record struct Value(bool Exists, JsonNode? Node);
    internal sealed record Change(DiffPathTarget Target, string? Before, string? After);

    public static ConfigurationJsonComparison Create(string original, string updated)
    {
        try
        {
            var before = Read(original);
            var after = Read(updated);
            var oldDocument = before.Exists ? Render(before.Node) : string.Empty;
            var newDocument = after.Exists ? Render(after.Node) : string.Empty;
            var changes = new List<Change>();
            var oldLines = LocateValues(oldDocument);
            var newLines = LocateValues(newDocument);

            Collect("$", string.Empty, before, after);
            return new(oldDocument, newDocument, changes);

            void Collect(string path, string label, Value left, Value right)
            {
                if (left.Exists == right.Exists && JsonNode.DeepEquals(left.Node, right.Node)) return;
                if (left.Node is JsonObject leftObject && right.Node is JsonObject rightObject)
                {
                    foreach (var name in leftObject.Select(item => item.Key).Union(rightObject.Select(item => item.Key), StringComparer.Ordinal))
                    {
                        var had = leftObject.TryGetPropertyValue(name, out var old);
                        var has = rightObject.TryGetPropertyValue(name, out var current);
                        var display = label.Length == 0 ? name : $"{label}.{name}";
                        Collect(PropertyPath(path, name), display, new(had, old), new(has, current));
                    }
                    return;
                }

                if (left.Node is JsonArray leftArray && right.Node is JsonArray rightArray)
                {
                    for (var index = 0; index < Math.Max(leftArray.Count, rightArray.Count); index++)
                    {
                        var had = index < leftArray.Count;
                        var has = index < rightArray.Count;
                        Collect($"{path}/{index}", $"{label}[{index}]", new(had, had ? leftArray[index] : null),
                            new(has, has ? rightArray[index] : null));
                    }
                    return;
                }

                var kind = left.Exists ? right.Exists ? EDiffLineType.Modified : EDiffLineType.Deleted : EDiffLineType.Added;
                var target = new DiffPathTarget(path, label.Length > 0 ? label : path, kind,
                    oldLines.TryGetValue(path, out var oldRange) ? oldRange : null,
                    newLines.TryGetValue(path, out var newRange) ? newRange : null);
                changes.Add(new(target, left.Exists ? Render(left.Node) : null, right.Exists ? Render(right.Node) : null));
            }
        }
        catch (JsonException)
        {
            return new(original, updated, []);
        }
    }

    private static Value Read(string value) =>
        string.IsNullOrWhiteSpace(value) ? new(false, null) : new(true, Sort(JsonNode.Parse(value)));

    private static JsonNode? Sort(JsonNode? value) => value switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item =>
            new KeyValuePair<string, JsonNode?>(item.Key, Sort(item.Value)))),
        JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
        _ => value?.DeepClone()
    };

    private static string Render(JsonNode? value) => value?.ToJsonString(Format) ?? "null";
    private static string PropertyPath(string parent, string name) => parent + "/" + name.Replace("~", "~0").Replace("/", "~1");

    private static Dictionary<string, DiffSourceLines> LocateValues(string formattedJson)
    {
        var locations = new Dictionary<string, DiffSourceLines>(StringComparer.Ordinal);
        if (formattedJson.Length == 0) return locations;
        var bytes = Encoding.UTF8.GetBytes(formattedJson);
        var reader = new Utf8JsonReader(bytes);
        var line = 1;
        var scanned = 0;
        if (reader.Read()) Visit(ref reader, "$");
        return locations;

        int CurrentLine(long at)
        {
            while (scanned < at)
            {
                if (bytes[scanned++] == (byte)'\n') line++;
            }
            return line;
        }

        void Visit(ref Utf8JsonReader item, string path)
        {
            var firstLine = CurrentLine(item.TokenStartIndex);
            if (item.TokenType == JsonTokenType.StartObject)
            {
                while (item.Read() && item.TokenType == JsonTokenType.PropertyName)
                {
                    var child = PropertyPath(path, item.GetString()!);
                    item.Read();
                    Visit(ref item, child);
                }
            }
            else if (item.TokenType == JsonTokenType.StartArray)
            {
                var index = 0;
                while (item.Read() && item.TokenType != JsonTokenType.EndArray)
                    Visit(ref item, $"{path}/{index++}");
            }

            locations.Add(path, new(firstLine, CurrentLine(item.TokenStartIndex)));
        }
    }
}
