namespace Monica.Modules;

/// <summary>Independent operational permissions for Swagger.</summary>
public static class SwaggerPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Swagger";
    /// <summary>Read OpenAPI documents and open the Swagger workbench.</summary>
    public const string View = "Swagger.View";
}
