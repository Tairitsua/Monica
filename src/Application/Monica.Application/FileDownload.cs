namespace Monica.Application;

/// <summary>Contains the content and attachment metadata for an HTTP file download.</summary>
/// <remarks>A successful HTTP projection takes ownership of the stream and disposes it after sending the response.</remarks>
public sealed class FileDownload
{
    private FileDownload(Stream content, string contentType, string fileName)
    {
        Content = content;
        ContentType = contentType;
        FileName = fileName;
    }

    /// <summary>Gets the stream to send. Position a seekable stream at the start of the file.</summary>
    public Stream Content { get; }

    /// <summary>Gets the MIME type of the content.</summary>
    public string ContentType { get; }

    /// <summary>Gets the suggested attachment name.</summary>
    public string FileName { get; }

    /// <summary>Creates a download from bytes. Keep the byte array unchanged until the download completes.</summary>
    public static FileDownload FromBytes(byte[] bytes, string contentType, string fileName) =>
        new(new MemoryStream(bytes, writable: false), contentType, fileName);

    /// <summary>Creates a download from a readable stream and transfers its disposal to the HTTP response.</summary>
    public static FileDownload FromStream(Stream stream, string contentType, string fileName) =>
        new(stream, contentType, fileName);
}
