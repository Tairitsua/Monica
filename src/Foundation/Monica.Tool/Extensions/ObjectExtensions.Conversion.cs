using System.Xml.Serialization;

namespace Monica.Tool.Extensions;

public static partial class ObjectExtensions
{
    /// <summary>Serializes a value using its declared XML contract.</summary>
    public static string ToXmlString<T>(this T obj) where T : class
    {
        var serializer = new XmlSerializer(typeof(T));

        using StringWriter sw = new();
        serializer.Serialize(sw, obj);
        return sw.ToString();
    }
}
