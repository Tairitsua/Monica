using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed partial class SwaggerUiMiddleware(RequestDelegate next, SwaggerUiOptions options)
{
    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web);
    private readonly string _prefix = options.RoutePrefix.Length == 0 ? "" : "/" + options.RoutePrefix.Trim('/');

    internal static Stream OpenIndexStream() => OpenAsset("index.html");

    private static Stream OpenAsset(string file) => typeof(SwaggerUiMiddleware).Assembly
        .GetManifestResourceStream($"Monica.WebApi.Swagger.Assets.{file}")!;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            await next(context);
            return;
        }

        var path = context.Request.Path;
        if (_prefix.Length != 0 && path.Equals(_prefix, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Redirect($"{_prefix[(_prefix.LastIndexOf('/') + 1)..]}/index.html{context.Request.QueryString}");
        }
        else if (path.Equals(_prefix + "/", StringComparison.OrdinalIgnoreCase) ||
                 path.Equals(_prefix + "/index.html", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = options.IndexStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            var template = await reader.ReadToEndAsync(context.RequestAborted);
            var config = JsonSerializer.Serialize(new { urls = options.Endpoints, options.PersistAuthorization }, JSON_OPTIONS)
                .Replace("%", "\\u0025", StringComparison.Ordinal);
            var html = Placeholders().Replace(template, match => match.Value switch
            {
                "%(DocumentTitle)" => WebUtility.HtmlEncode(options.DocumentTitle),
                "%(HeadContent)" => options.HeadContent,
                _ => config
            });
            var content = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = content.Length;
            if (options.CacheLifetime is { } lifetime)
                context.Response.Headers.CacheControl = $"public, max-age={(long)lifetime.TotalSeconds}";
            if (!HttpMethods.IsHead(context.Request.Method))
                await context.Response.Body.WriteAsync(content, context.RequestAborted);
        }
        else if (path.Equals(_prefix + "/monica-openapi.css", StringComparison.OrdinalIgnoreCase))
        {
            await WriteAsset(context, "monica-openapi.css", "text/css; charset=utf-8");
        }
        else if (path.Equals(_prefix + "/monica-openapi.js", StringComparison.OrdinalIgnoreCase))
        {
            await WriteAsset(context, "monica-openapi.js", "text/javascript; charset=utf-8");
        }
        else
        {
            await next(context);
        }
    }

    private static async Task WriteAsset(HttpContext context, string file, string contentType)
    {
        using var stream = OpenAsset(file);
        context.Response.ContentType = contentType;
        context.Response.ContentLength = stream.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
            await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    [GeneratedRegex(@"%\((DocumentTitle|HeadContent|ConfigObject)\)")]
    private static partial Regex Placeholders();
}
