using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Models;
using Monica.Core.XmlDocumentation.Abstractions;

namespace Monica.AI.Skills.Internal;

internal sealed class OperationHttpFailure(System.Net.HttpStatusCode status, JsonElement payload)
    : HttpRequestException($"Public operation returned HTTP {(int)status}.", null, status)
{
    internal JsonElement Payload { get; } = payload;
}

/// <summary>Projects a generated public binding. The receiving HTTP endpoint still owns admission and execution.</summary>
internal sealed class HttpOperationTool : AIFunction
{
    private readonly string _client;
    private readonly OperationHttpBinding _binding;
    private readonly string[] _parameters;
    private readonly RoutePattern _route;
    private readonly JsonSerializerOptions _json;

    internal static ToolDisposition Classify(ApplicationOperationDefinition op)
    {
        var inputs = op.PublicHttpBinding!.ParameterSources;
        if (inputs.Any(source => source is OperationParameterSource.Form or OperationParameterSource.RpcArgument))
            return ToolDisposition.UnsupportedInput;
        var output = ResponseType(op);
        if (typeof(IResult).IsAssignableFrom(output) || typeof(Stream).IsAssignableFrom(output) ||
            output.IsGenericType && output.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>) ||
            output.GetGenericArguments().Any(t => t.FullName == "Monica.Application.FileDownload") ||
            output == typeof(void) || output == typeof(Task))
            return ToolDisposition.UnsupportedOutput;
        return ToolDisposition.Published;
    }

    private static Type ResponseType(ApplicationOperationDefinition op)
    {
        var type = op.Declaration.ReturnType;
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
            ? type.GetGenericArguments()[0] : type;
    }

    internal HttpOperationTool(ApplicationOperationDefinition op, string name, string client,
        JsonSerializerOptions json, IXmlDocumentationService docs)
    {
        _binding = op.PublicHttpBinding!;
        _route = RoutePatternFactory.Parse(_binding.Route);
        _client = client;
        _json = json;
        var method = op.Binding?.Method ?? op.Declaration;
        _parameters = method.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken))
            .Select(p => p.Name!).ToArray();
        if (_parameters.Length != _binding.ParameterSources.Count)
            throw new InvalidOperationException($"Public binding mismatch for '{op.OperationId}'.");
        Name = name;
        Description = SkillDescriptionResolver.ResolveMethod(method, docs);
        JsonSchema = AIJsonUtilities.CreateFunctionJsonSchema(method, serializerOptions: json,
            inferenceOptions: new AIJsonSchemaCreateOptions
            {
                IncludeParameter = p => p.ParameterType != typeof(CancellationToken),
                ParameterDescriptionProvider = p => SkillDescriptionResolver.ResolveParameter(p, docs)
            });
        ReturnJsonSchema = AIJsonUtilities.CreateJsonSchema(ResponseType(op), serializerOptions: json);
    }

    public override string Name { get; }
    public override string Description { get; }
    public override JsonElement JsonSchema { get; }
    public override JsonElement? ReturnJsonSchema { get; }
    public override JsonSerializerOptions JsonSerializerOptions => _json;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        Dictionary<string, string> route = new(StringComparer.OrdinalIgnoreCase);
        List<KeyValuePair<string, string?>> query = [];
        string? body = null;
        for (var i = 0; i < _parameters.Length; i++)
        {
            var key = _parameters[i];
            if (!arguments.TryGetValue(key, out var raw)) continue;
            var value = raw is JsonElement element ? element : JsonSerializer.SerializeToElement(raw, _json);
            switch (_binding.ParameterSources[i])
            {
                case OperationParameterSource.Route:
                    var segment = Scalar(value);
                    if (segment is "" or "." or ".." || segment.Contains('/') || segment.Contains('\\'))
                        throw new ArgumentException($"Invalid route parameter '{key}'.");
                    route.Add(key, Uri.EscapeDataString(segment));
                    break;
                case OperationParameterSource.Query:
                    if (value.ValueKind != JsonValueKind.Null) query.Add(new(key, Scalar(value)));
                    break;
                case OperationParameterSource.QueryObject:
                    if (value.ValueKind == JsonValueKind.Null) break;
                    foreach (var field in value.EnumerateObject())
                    {
                        if (field.Value.ValueKind == JsonValueKind.Array)
                            foreach (var item in field.Value.EnumerateArray()) query.Add(new(field.Name, Scalar(item)));
                        else if (field.Value.ValueKind != JsonValueKind.Null)
                            query.Add(new(field.Name, Scalar(field.Value)));
                    }
                    break;
                case OperationParameterSource.Body:
                    body = value.GetRawText();
                    break;
            }
        }

        var path = new StringBuilder();
        foreach (var segment in _route.PathSegments)
        {
            if (segment.Parts is [RoutePatternParameterPart { IsOptional: true } optional] &&
                !route.ContainsKey(optional.Name)) continue;
            if (path.Length > 0) path.Append('/');
            foreach (var part in segment.Parts)
            {
                path.Append(part switch
                {
                    RoutePatternLiteralPart literal => literal.Content,
                    RoutePatternSeparatorPart separator => separator.Content,
                    RoutePatternParameterPart p => route.GetValueOrDefault(p.Name) ?? p.Default?.ToString()
                        ?? throw new ArgumentException($"Missing route parameter '{p.Name}'."),
                    _ => throw new InvalidOperationException($"Unsupported route '{_binding.Route}'.")
                });
            }
        }
        using var client = arguments.Services!.GetRequiredService<IHttpClientFactory>().CreateClient(_client);
        if (client.BaseAddress is null)
            throw new InvalidOperationException($"Configure BaseAddress on the named HTTP client '{_client}'.");
        var relative = new Uri("./" + path + QueryString.Create(query), UriKind.Relative);
        using var request = new HttpRequestMessage(new HttpMethod(_binding.Method), relative);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (Activity.Current is { Source.Name: "Monica.Skills" } activity)
            activity.SetTag("http.response.status_code", (int)response.StatusCode);
        if (!response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType is
            not ("application/json" or "application/problem+json"))
            response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var payload = document.RootElement.Clone();
        return response.IsSuccessStatusCode ? payload : throw new OperationHttpFailure(response.StatusCode, payload);
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => throw new ArgumentException("Expected a scalar HTTP value.")
    };
}
