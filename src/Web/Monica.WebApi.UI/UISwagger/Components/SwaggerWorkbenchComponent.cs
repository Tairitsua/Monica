using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.UI.Shared.Components.Visual;
using Monica.WebApi.UI.Localization;
using Monica.WebApi.UI.Pages;
using Monica.WebApi.UI.UISwagger.Services;

namespace Monica.WebApi.UI.UISwagger.Components;

/// <summary>Common workbench composition context shared by the page's feature components.</summary>
public abstract class SwaggerWorkbenchComponent : ComponentBase
{
    [CascadingParameter] public UISwaggerPage Work { get; set; } = null!;
    [Inject] protected IStringLocalizer<SwaggerUiResource> L { get; set; } = null!;
    protected SwaggerWorkbenchSession Session => Work.Session;

    protected static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "HUB"];
    protected static string MethodClass(string method) => "m-" + method.ToLowerInvariant();
    protected static string StatusToneClass(string statusCode) => statusCode.FirstOrDefault() switch
    {
        '2' => "m-post",
        '3' => "m-get",
        '4' => "m-put",
        '5' => "m-delete",
        _ => string.Empty
    };
    protected static MoVisualRole MethodRole(string method) => method switch
    {
        "GET" => MoVisualRole.Info, "POST" => MoVisualRole.Success, "PUT" => MoVisualRole.Warning,
        "PATCH" => MoVisualRole.Primary, "DELETE" => MoVisualRole.Error, "HUB" => MoVisualRole.Third,
        _ => MoVisualRole.Neutral
    };

    protected RenderFragment Mark(MoVisualRole role, string value) => builder =>
    {
        builder.OpenComponent<MoValueMark>(0);
        builder.AddAttribute(1, nameof(MoValueMark.Role), role);
        builder.AddAttribute(2, nameof(MoValueMark.ChildContent), (RenderFragment)(content => content.AddContent(0, value)));
        builder.CloseComponent();
    };

    protected string StatusText(SwaggerDocumentStatus status) => status switch
    {
        SwaggerDocumentStatus.Ready => L["Overview:Ready"],
        SwaggerDocumentStatus.Loading => L["Overview:Loading"],
        SwaggerDocumentStatus.Failed => L["Overview:Failed"],
        _ => L["Overview:Unloaded"]
    };
}

