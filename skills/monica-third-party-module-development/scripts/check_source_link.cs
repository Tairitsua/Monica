#:property PublishAot=false
using System.Reflection.Metadata;
using System.Text.Json;

// Inspect the module's portable PDB metadata without loading any package assembly.
try
{
    var sourceLink = new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A");
    using var stream = new MemoryStream();
    Console.OpenStandardInput().CopyTo(stream);
    stream.Position = 0;
    using var pdb = MetadataReaderProvider.FromPortablePdbStream(stream);
    var reader = pdb.GetMetadataReader();
    var value = reader.CustomDebugInformation
        .Select(reader.GetCustomDebugInformation)
        .Where(item => item.Parent.Kind == HandleKind.ModuleDefinition && reader.GetGuid(item.Kind) == sourceLink)
        .Select(item => item.Value)
        .SingleOrDefault();
    if (value.IsNil)
    {
        Console.Error.WriteLine("Portable PDB has no Source Link metadata.");
        return 1;
    }

    using var source = JsonDocument.Parse(reader.GetBlobBytes(value));
    foreach (var mapping in source.RootElement.GetProperty("documents").EnumerateObject())
    {
        if (mapping.Value.GetString() == args[0] && mapping.Name.EndsWith('*') &&
            reader.Documents.Any(handle => reader.GetString(reader.GetDocument(handle).Name)
                .StartsWith(mapping.Name[..^1], StringComparison.Ordinal)))
        {
            return 0;
        }
    }

    Console.Error.WriteLine("Source Link does not map a PDB document to the package repository and commit.");
    return 1;
}
catch (Exception error) when (error is BadImageFormatException or JsonException or InvalidOperationException or KeyNotFoundException)
{
    Console.Error.WriteLine("Invalid portable PDB or Source Link metadata.");
    return 1;
}
