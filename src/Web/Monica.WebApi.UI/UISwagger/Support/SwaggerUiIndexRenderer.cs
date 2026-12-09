using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Net.Http.Headers;
using Monica.WebApi.UI.Localization;
using Monica.WebApi.UI.UISwagger.Models;
using Monica.UI.Theming;
using Monica.WebApi.Swagger.Abstractions;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.UI.UISwagger.Support;

/// <summary>
/// Adds per-request localization and mounted URLs to the host's original Swagger index template.
/// </summary>
internal sealed class SwaggerUiIndexRenderer(
    IHttpContextAccessor httpContextAccessor,
    IStringLocalizer<SwaggerUiResource> localizer,
    ThemePreference defaults,
    IReadOnlyList<SwaggerNavigationButton> buttons) : ISwaggerUIOptionsEnhancer
{
    internal const string CONFIGURATION_ELEMENT_ID = "mo-swagger-config";
    private const string HEAD_CONTENT_PLACEHOLDER = "%(HeadContent)";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IReadOnlyList<SwaggerUiThemeDefinition> _themes = SwaggerUiThemeCatalog.Create();

    void ISwaggerUIOptionsEnhancer.Apply(SwaggerUiOptions options) => Configure(options);

    internal void Configure(SwaggerUiOptions options)
    {
        var originalIndex = options.IndexStream;
        options.IndexStream = () => Render(originalIndex);
    }

    private Dictionary<string, string> GetLabels() => new()
    {
        ["navigation"] = localizer["Navigation:Label"],
        ["switchToLight"] = localizer["Actions:SwitchToLight"],
        ["switchToDark"] = localizer["Actions:SwitchToDark"],
        ["light"] = localizer["Explorer:Light"],
        ["dark"] = localizer["Explorer:Dark"],
        ["document"] = localizer["Explorer:Document"],
        ["search"] = localizer["Explorer:Search"],
        ["authorize"] = localizer["Explorer:Authorize"],
        ["authorized"] = localizer["Explorer:Authorized"],
        ["close"] = localizer["Actions:Close"],
        ["copy"] = localizer["Actions:Copy"],
        ["copied"] = localizer["Explorer:Copied"],
        ["copyUnavailable"] = localizer["Explorer:CopyUnavailable"],
        ["rawJson"] = localizer["Explorer:RawJson"],
        ["baseUrl"] = localizer["Explorer:BaseUrl"],
        ["operations"] = localizer["Explorer:Operations"],
        ["expandAll"] = localizer["Explorer:ExpandAll"],
        ["collapseAll"] = localizer["Explorer:CollapseAll"],
        ["noMatches"] = localizer["Explorer:NoMatches"],
        ["loading"] = localizer["Explorer:Loading"],
        ["loadFailed"] = localizer["Explorer:LoadFailed"],
        ["invalidUrl"] = localizer["Explorer:InvalidUrl"],
        ["defaultTag"] = localizer["Explorer:DefaultTag"],
        ["deprecated"] = localizer["Explorer:Deprecated"],
        ["secured"] = localizer["Explorer:Secured"],
        ["docOnly"] = localizer["Explorer:DocOnly"],
        ["signalrDocOnly"] = localizer["Explorer:SignalrDocOnly"],
        ["docOnlyMessage"] = localizer["Explorer:DocOnlyMessage"],
        ["signalrMessage"] = localizer["Explorer:SignalrMessage"],
        ["operationId"] = localizer["Explorer:OperationId"],
        ["parameters"] = localizer["Explorer:Parameters"],
        ["name"] = localizer["Explorer:Name"],
        ["location"] = localizer["Explorer:Location"],
        ["type"] = localizer["Explorer:Type"],
        ["description"] = localizer["Explorer:Description"],
        ["value"] = localizer["Explorer:Value"],
        ["required"] = localizer["Explorer:Required"],
        ["optional"] = localizer["Explorer:Optional"],
        ["defaultValue"] = localizer["Explorer:DefaultValue"],
        ["cookieReadOnly"] = localizer["Explorer:CookieReadOnly"],
        ["headerReadOnly"] = localizer["Explorer:HeaderReadOnly"],
        ["requestBody"] = localizer["Explorer:RequestBody"],
        ["mediaType"] = localizer["Explorer:MediaType"],
        ["sample"] = localizer["Explorer:Sample"],
        ["schema"] = localizer["Explorer:Schema"],
        ["responses"] = localizer["Explorer:Responses"],
        ["tryIt"] = localizer["Explorer:TryIt"],
        ["execute"] = localizer["Explorer:Execute"],
        ["cancel"] = localizer["Explorer:Cancel"],
        ["format"] = localizer["Explorer:Format"],
        ["reset"] = localizer["Explorer:Reset"],
        ["copyCurl"] = localizer["Explorer:CopyCurl"],
        ["requestPreview"] = localizer["Explorer:RequestPreview"],
        ["requiredValue"] = localizer["Explorer:RequiredValue"],
        ["invalidJson"] = localizer["Explorer:InvalidJson"],
        ["running"] = localizer["Explorer:Running"],
        ["cancelled"] = localizer["Explorer:Cancelled"],
        ["networkError"] = localizer["Explorer:NetworkError"],
        ["responseHeaders"] = localizer["Explorer:ResponseHeaders"],
        ["responseBody"] = localizer["Explorer:ResponseBody"],
        ["duration"] = localizer["Explorer:Duration"],
        ["copyBody"] = localizer["Explorer:CopyBody"],
        ["download"] = localizer["Explorer:Download"],
        ["schemas"] = localizer["Explorer:Schemas"],
        ["searchSchemas"] = localizer["Explorer:SearchSchemas"],
        ["recursive"] = localizer["Explorer:Recursive"],
        ["nullable"] = localizer["Explorer:Nullable"],
        ["additionalProperties"] = localizer["Explorer:AdditionalProperties"],
        ["enumValues"] = localizer["Explorer:EnumValues"],
        ["onePerLine"] = localizer["Explorer:OnePerLine"],
        ["noCredentials"] = localizer["Explorer:NoCredentials"],
        ["requestOrigin"] = localizer["Explorer:RequestOrigin"],
        ["token"] = localizer["Explorer:Token"],
        ["username"] = localizer["Explorer:Username"],
        ["password"] = localizer["Explorer:Password"],
        ["apiKey"] = localizer["Explorer:ApiKey"],
        ["apply"] = localizer["Explorer:Apply"],
        ["clear"] = localizer["Explorer:Clear"],
        ["noDocuments"] = localizer["Explorer:NoDocuments"],
    };

    internal Stream Render(Func<Stream> originalIndex)
    {
        string template;
        using (var original = originalIndex())
        using (var reader = new StreamReader(
                   original, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true))
        {
            template = reader.ReadToEnd();
        }

        var context = httpContextAccessor.HttpContext;
        var pathBase = context?.Request.PathBase ?? PathString.Empty;
        if (context is not null)
        {
            var existingVary = context.Response.Headers.Vary.ToString().Split(',');
            if (!existingVary.Any(static value => value.Trim() is "*"
                    || value.Trim().Equals("Cookie", StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.Headers.Append(HeaderNames.Vary, "Cookie");
            }
        }

        var configuration = new SwaggerUiBootstrapConfiguration(
            Array.AsReadOnly(buttons.Select(button => new SwaggerUiNavigationLink(
                    button.Name,
                    SwaggerUiUrlResolver.Navigation(pathBase, button.Path),
                    button.Description,
                    button.Order))
                .ToArray()),
            defaults,
            _themes,
            new SwaggerUiStorageConfiguration(
                ThemePreference.BrowserStorageKey,
                SwaggerUiUrlResolver.Asset(pathBase, "Monica.UI/js/mo-browser-storage.js")),
            GetLabels(),
            CultureInfo.CurrentUICulture.Name);

        // Keep the HTML-safe serializer independent from a host's relaxed API JSON escaping settings.
        // Encode percent within JSON so caller text cannot be reinterpreted as an index placeholder.
        var json = JsonSerializer.Serialize(configuration, JsonOptions).Replace("%", "\\u0025", StringComparison.Ordinal);
        var fontsUrl = SwaggerUiUrlResolver.Asset(pathBase, "Monica.UI/css/mo-fonts.css");
        var stylesUrl = SwaggerUiUrlResolver.Asset(pathBase, "Monica.WebApi.UI/UISwagger/custom.css");
        var scriptUrl = SwaggerUiUrlResolver.Asset(pathBase, "Monica.WebApi.UI/UISwagger/custom.js");
        var injection = $$"""

            <script id="{{CONFIGURATION_ELEMENT_ID}}" type="application/json">{{json}}</script>
            <link rel="stylesheet" href="{{System.Net.WebUtility.HtmlEncode(fontsUrl)}}" />
            <link rel="stylesheet" href="{{System.Net.WebUtility.HtmlEncode(stylesUrl)}}" />
            <script src="{{System.Net.WebUtility.HtmlEncode(scriptUrl)}}"></script>
            """;

        var insertion = template.IndexOf(HEAD_CONTENT_PLACEHOLDER, StringComparison.Ordinal);
        if (insertion >= 0)
        {
            insertion += HEAD_CONTENT_PLACEHOLDER.Length;
        }
        else
        {
            insertion = template.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (insertion < 0)
            {
                insertion = template.Length;
            }
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(template.Insert(insertion, injection)), writable: false);
    }
}
