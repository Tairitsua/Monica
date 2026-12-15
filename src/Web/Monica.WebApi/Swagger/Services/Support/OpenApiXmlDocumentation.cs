using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.Extensions.Logging;
using Monica.Core.XmlDocumentation;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>One immutable XML documentation set shared by the host's documents.</summary>
internal sealed partial class OpenApiXmlDocumentation
{
    private readonly IReadOnlyDictionary<string, XElement> _members;
    private readonly ConcurrentDictionary<MemberInfo, string?> _summaries = new();

    private OpenApiXmlDocumentation(Dictionary<string, XElement> members) => _members = members;

    internal XElement? Find(MemberInfo member) => _members.GetValueOrDefault(XmlDocumentationMemberId.GetId(member));

    internal string? Summary(MemberInfo member) => _summaries.GetOrAdd(member,
        static (key, documentation) => Text(documentation.Find(key)?.Element("summary")), this);

    internal string? FindSummaryXml(FieldInfo field) => Find(field)?.Element("summary")?.CreateNavigator().InnerXml;

    internal static string? Text(XElement? element)
    {
        if (element is null) return null;
        var text = Whitespace().Replace(string.Concat(element.Nodes().Select(RenderNode)).Trim(), " ");
        return text.Length == 0 ? null : text;
    }

    private static string RenderNode(XNode node) => node switch
    {
        XText text => text.Value,
        XElement { Name.LocalName: "see" or "seealso" } link =>
            link.Value.Length > 0 ? link.Value : (string?)link.Attribute("langword") ??
                ((string?)link.Attribute("cref"))?.Split(':', 2).Last() ?? "",
        XElement { Name.LocalName: "paramref" or "typeparamref" } parameter => (string?)parameter.Attribute("name") ?? "",
        XElement element => string.Concat(element.Nodes().Select(RenderNode)),
        _ => ""
    };

    internal static OpenApiXmlDocumentation Load(IEnumerable<string> paths, bool resolveInheritDoc, ILogger? logger)
    {
        var members = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var member in XDocument.Load(path).Descendants("member"))
                    if ((string?)member.Attribute("name") is { } name)
                        members.TryAdd(name, member);
            }
            catch (Exception error) when (error is IOException or XmlException or UnauthorizedAccessException)
            {
                logger?.LogWarning(error, "Failed to load XML documentation file: {FilePath}", path);
            }
        }
        if (resolveInheritDoc)
        {
            var resolved = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var name in members.Keys)
                Resolve(name, members, resolved, []);
            members = resolved;
        }
        return new OpenApiXmlDocumentation(members);
    }

    private static XElement? Resolve(string name, IReadOnlyDictionary<string, XElement> source,
        Dictionary<string, XElement> resolved, HashSet<string> visiting)
    {
        if (resolved.TryGetValue(name, out var cached)) return cached;
        if (!source.TryGetValue(name, out var original) || !visiting.Add(name)) return null;
        var member = new XElement(original);
        foreach (var inherit in member.Descendants("inheritdoc").ToArray())
        {
            if ((string?)inherit.Attribute("cref") is not { } target ||
                Resolve(target, source, resolved, visiting) is not { } inherited) continue;
            var parent = inherit.Parent!;
            if (parent == member)
            {
                var existing = member.Elements().Select(Identity).ToHashSet();
                foreach (var section in inherited.Elements().Where(p => p.Name != "inheritdoc"))
                    if (existing.Add(Identity(section))) inherit.AddBeforeSelf(new XElement(section));
                inherit.Remove();
            }
            else
            {
                var section = inherited.Elements().FirstOrDefault(element => Identity(element) == Identity(parent));
                inherit.ReplaceWith(section?.Nodes());
            }
        }
        visiting.Remove(name);
        resolved.Add(name, member);
        return member;
    }

    private static (XName, string?) Identity(XElement element) =>
        (element.Name, (string?)(element.Attribute("name") ?? element.Attribute("cref") ?? element.Attribute("code")));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
