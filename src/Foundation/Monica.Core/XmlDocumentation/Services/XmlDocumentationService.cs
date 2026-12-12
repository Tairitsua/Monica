using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.XPath;
using Microsoft.Extensions.Logging;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.Core.XmlDocumentation.Models;

namespace Monica.Core.XmlDocumentation.Services;

/// <summary>
/// Default implementation of <see cref="IXmlDocumentationService" />.
/// </summary>
internal sealed class XmlDocumentationService(ILogger<XmlDocumentationService> logger) : IXmlDocumentationService
{
    private readonly ConcurrentDictionary<string, XmlDocumentCacheInfo?> _documentCache = new();
    private static readonly Regex CleanWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex RemoveTagsRegex = new(@"<[^>]*>", RegexOptions.Compiled);

    /// <summary>
    /// Gets XML documentation for a method.
    /// </summary>
    public XmlMethodDocumentation? GetMethodDocumentation(MethodInfo method)
    {
        try
        {
            var assembly = method.DeclaringType?.Assembly;
            if (assembly == null) return null;

            var navigator = GetOrCreateNavigator(assembly);
            if (navigator == null) return null;

            var memberName = XmlDocumentationMemberId.GetId(method);
            var xpath = $"/doc/members/member[@name='{memberName}']";
            var node = navigator.SelectSingleNode(xpath);

            if (node == null) return null;

            var documentation = new XmlMethodDocumentation();

            // Read the summary element.
            var summaryNode = node.SelectSingleNode("summary");
            if (summaryNode != null)
            {
                documentation.Summary = CleanDocumentation(summaryNode.Value);
            }

            // Read the returns element.
            var returnsNode = node.SelectSingleNode("returns");
            if (returnsNode != null)
            {
                documentation.Returns = CleanDocumentation(returnsNode.Value);
            }

            // Read the remarks element.
            var remarksNode = node.SelectSingleNode("remarks");
            if (remarksNode != null)
            {
                documentation.Remarks = CleanDocumentation(remarksNode.Value);
            }

            // Read parameter descriptions.
            var paramNodes = node.Select("param");
            while (paramNodes.MoveNext())
            {
                var paramNode = paramNodes.Current;
                var paramName = paramNode?.GetAttribute("name", "");
                if (!string.IsNullOrEmpty(paramName) && paramNode != null)
                {
                    documentation.Parameters[paramName] = CleanDocumentation(paramNode.Value);
                }
            }

            // Read exception descriptions.
            var exceptionNodes = node.Select("exception");
            while (exceptionNodes.MoveNext())
            {
                var exceptionNode = exceptionNodes.Current;
                var exceptionType = exceptionNode?.GetAttribute("cref", "");
                if (!string.IsNullOrEmpty(exceptionType) && exceptionNode != null)
                {
                    // Normalize the cref value (for example "T:System.ArgumentException" => "ArgumentException").
                    var cleanType = exceptionType.StartsWith("T:") ? exceptionType.Substring(2) : exceptionType;
                    cleanType = cleanType.Contains('.') ? cleanType.Substring(cleanType.LastIndexOf('.') + 1) : cleanType;
                    documentation.Exceptions[cleanType] = CleanDocumentation(exceptionNode.Value);
                }
            }

            return documentation;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get method documentation for {Method}", method.Name);
            return null;
        }
    }

    /// <summary>
    /// Gets the summary documentation for a type.
    /// </summary>
    public string? GetTypeDocumentation(Type type)
    {
        try
        {
            var assembly = type.Assembly;
            var navigator = GetOrCreateNavigator(assembly);
            if (navigator == null) return null;

            var memberName = XmlDocumentationMemberId.GetId(type);
            var xpath = $"/doc/members/member[@name='{memberName}']/summary";
            var node = navigator.SelectSingleNode(xpath);

            return node != null ? CleanDocumentation(node.Value) : null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get type documentation for {Type}", type.FullName);
            return null;
        }
    }

    /// <summary>
    /// Clears the cached XML documents.
    /// </summary>
    public void ClearCache()
    {
        _documentCache.Clear();
        logger.LogInformation("XML documentation cache cleared");
    }

    /// <inheritdoc />
    public IReadOnlyList<XmlDocumentCacheInfo> GetCachedDocuments() =>
        _documentCache.Values.OfType<XmlDocumentCacheInfo>().ToList();

    private XPathNavigator? GetOrCreateNavigator(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (string.IsNullOrEmpty(name)) return null;

        // Cache the document (including misses) and give each lookup its own cursor.
        return _documentCache.GetOrAdd(name, LoadDocument, assembly)?.Document?.CreateNavigator();
    }

    private XmlDocumentCacheInfo? LoadDocument(string name, Assembly assembly)
    {
        if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location)) return null;
        var path = Path.ChangeExtension(assembly.Location, ".xml");
        if (!File.Exists(path))
        {
            logger.LogWarning("Missing XML documentation at {FilePath}. Enable GenerateDocumentationFile in the project.", path);
            return null;
        }

        try
        {
            return new XmlDocumentCacheInfo
            {
                AssemblyName = name,
                XmlFilePath = path,
                Document = new XPathDocument(path),
                CachedAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load XML documentation from {Path}", path);
            return null;
        }
    }

    /// <summary>
    /// Normalizes raw XML documentation text.
    /// </summary>
    private static string CleanDocumentation(string xmlContent)
    {
        if (string.IsNullOrEmpty(xmlContent))
            return string.Empty;

        // Collapse repeated whitespace and line breaks.
        var cleaned = CleanWhitespaceRegex.Replace(xmlContent.Trim(), " ");

        // Remove any remaining XML tags.
        cleaned = RemoveTagsRegex.Replace(cleaned, "");

        return cleaned.Trim();
    }
}
