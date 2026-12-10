namespace Monica.WebApi.UI.UISwagger.Models;

/// <summary>Browser request contract; the browser validates the destination before using credentials.</summary>
public sealed record SwaggerHttpRequest(string Method, string Url, string ContentType, string? Body,
    Dictionary<string, string> Headers, IReadOnlyList<SwaggerFormField> Form, string[] AllowedOrigins,
    int MaxInlineResponseBytes, string Credentials = "same-origin");

/// <summary>A text field or a browser file input name.</summary>
public sealed record SwaggerFormField(string Name, string Value, bool File = false);

/// <summary>Browser response evidence. Binary payloads are retained in the browser by token, not copied to the server.</summary>
public sealed record SwaggerHttpResult(int Status = 0, string? StatusText = null,
    Dictionary<string, string>? Headers = null, long SizeBytes = 0, double ElapsedMs = 0, string? ContentType = null,
    bool IsImage = false, string? ImageObjectUrl = null, string? BodyText = null, bool IsTruncated = false,
    bool IsBinary = false, string? DownloadToken = null, bool Aborted = false, string? Error = null);

