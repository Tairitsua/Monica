using System.Xml.XPath;

namespace Monica.Core.XmlDocumentation.Models;

/// <summary>
/// Read-only metadata for a cached XML document. Each lookup creates its own navigator.
/// </summary>
public class XmlDocumentCacheInfo
{
    /// <summary>
    /// Assembly name.
    /// </summary>
    public string AssemblyName { get; init; } = string.Empty;

    /// <summary>
    /// XML file path.
    /// </summary>
    public string XmlFilePath { get; init; } = string.Empty;

    /// <summary>
    /// Cached XPath document.
    /// </summary>
    public XPathDocument? Document { get; init; }

    /// <summary>
    /// Time when the document was cached.
    /// </summary>
    public DateTime CachedAt { get; init; }
}
