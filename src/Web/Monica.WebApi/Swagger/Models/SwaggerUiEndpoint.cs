namespace Monica.WebApi.Swagger.Models;

/// <summary>A named OpenAPI document destination in the Explorer's document selector.</summary>
public sealed class SwaggerUiEndpoint
{
    /// <summary>Gets or sets the absolute or UI-relative document URL.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the label displayed by the document selector.</summary>
    public string Name { get; set; } = string.Empty;
}
