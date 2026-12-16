using System.Reflection;
using System.Runtime.CompilerServices;

namespace Monica.Tool.IO;

/// <summary>Reads text resources from the calling assembly.</summary>
public static class FileSystem
{
    /// <summary>Accepts a full manifest name or an assembly-relative name. Returns null for a missing resource.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string? ReadEmbeddedResource(string fileUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileUri);

        var assembly = Assembly.GetCallingAssembly();
        var assemblyName = assembly.GetName().Name;
        using var stream = assembly.GetManifestResourceStream(fileUri) ??
                           (assemblyName == null
                               ? null
                               : assembly.GetManifestResourceStream($"{assemblyName}.{fileUri.TrimStart('.')}"));
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
