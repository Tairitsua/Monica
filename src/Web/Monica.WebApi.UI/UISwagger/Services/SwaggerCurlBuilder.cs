using System.Text;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Builds one request from a selected documented operation and its current draft, and formats an equivalent curl command.</summary>
public static class SwaggerCurlBuilder
{
    public static string[] AllowedOrigins(SwaggerDocumentModel document, Uri applicationBase) =>
        document.Servers.Select(server => ResolveServer(applicationBase, server.Url))
            .OfType<Uri>().Select(uri => uri.GetLeftPart(UriPartial.Authority)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static Uri? ResolveServer(Uri applicationBase, string server)
    {
        if (string.IsNullOrWhiteSpace(server) || server == "/") return applicationBase;
        if (Uri.TryCreate(server, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            return absolute;
        if (server.Contains(':') || server.Contains('\\') || server.StartsWith("//", StringComparison.Ordinal))
            return null;
        return new Uri(applicationBase, server.TrimStart('/'));
    }

    public static SwaggerHttpRequest BuildRequest(SwaggerDocumentModel doc, SwaggerOperationModel operation,
        SwaggerRequestDraft draft, int serverIndex, Uri applicationBase, IReadOnlyDictionary<string, SwaggerAuthCredential> credentials,
        int maxInlineResponseBytes, bool maskSecrets = false)
    {
        var server = ResolveServer(applicationBase, doc.Servers.Length > serverIndex && serverIndex >= 0
            ? doc.Servers[serverIndex].Url : "/") ?? throw new ArgumentException("Invalid documented server URL.");
        var path = operation.Path;
        var query = new List<KeyValuePair<string, string>>();
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in operation.Parameters)
        {
            if (!draft.Parameters.TryGetValue((parameter.Location, parameter.Name), out var values)) continue;
            var isApiKey = doc.SecuritySchemes.Any(scheme => scheme.Kind.Equals("ApiKey", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(scheme.Location, parameter.Location, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(scheme.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
            var actual = values.Where(value => value.Length != 0)
                .Select(value => maskSecrets && isApiKey ? "***" : value).ToArray();
            if (actual.Length == 0) continue;
            switch (parameter.Location.ToLowerInvariant())
            {
                case "path":
                    path = path.Replace("{" + parameter.Name + "}", string.Join(",", actual.Select(Uri.EscapeDataString)), StringComparison.Ordinal);
                    break;
                case "query":
                    if (parameter.Explode)
                        query.AddRange(actual.Select(value => KeyValuePair.Create(parameter.Name, value)));
                    else query.Add(KeyValuePair.Create(parameter.Name, string.Join(",", actual)));
                    break;
                case "header":
                    var value = maskSecrets && IsSecretHeader(parameter.Name) ? "***" : string.Join(",", actual);
                    headers[parameter.Name] = value;
                    break;
            }
        }

        var requirement = operation.SecurityRequirements.FirstOrDefault(group =>
            group.All(id => credentials.TryGetValue(id, out var credential) && credential.IsSet));
        if (!requirement.IsDefaultOrEmpty)
        {
            foreach (var id in requirement)
            {
                var scheme = doc.SecuritySchemes.FirstOrDefault(item => item.Id == id);
                if (scheme is null || !credentials.TryGetValue(id, out var credential)) continue;
                var secret = maskSecrets ? "***" : credential.Value;
                if (scheme.Kind.Equals("Http", StringComparison.OrdinalIgnoreCase))
                {
                    if (scheme.Scheme?.Equals("bearer", StringComparison.OrdinalIgnoreCase) == true)
                        headers["Authorization"] = "Bearer " + SwaggerJwtPeek.TrimBearer(secret);
                    else if (scheme.Scheme?.Equals("basic", StringComparison.OrdinalIgnoreCase) == true)
                        headers["Authorization"] = "Basic " + (maskSecrets ? "***" :
                            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Value}")));
                }
                else if (scheme.Kind.Equals("ApiKey", StringComparison.OrdinalIgnoreCase) && scheme.Name is { } name)
                {
                    if (scheme.Location?.Equals("Header", StringComparison.OrdinalIgnoreCase) == true)
                        headers[name] = secret;
                    else if (scheme.Location?.Equals("Query", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        query.RemoveAll(pair => pair.Key.Equals(name, StringComparison.Ordinal));
                        query.Add(KeyValuePair.Create(name, secret));
                    }
                }
            }
        }

        var url = server.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" + path.TrimStart('/');
        if (query.Count > 0)
            url += "?" + string.Join("&", query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        var media = draft.ContentType;
        var isForm = media.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) ||
            media.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
        var isBinary = operation.RequestBody?.Content.FirstOrDefault(item => item.ContentType == media)?.Schema.Format == "binary"
            || media == "application/octet-stream";
        var form = draft.FormValues.Select(pair => new SwaggerFormField(pair.Key, pair.Value))
            .Concat(draft.FileNames.Select(pair => new SwaggerFormField(pair.Key, pair.Value, true))).ToArray();
        return new SwaggerHttpRequest(operation.Method, url, media,
            media.Length == 0 || isForm || isBinary ? null : draft.Body, headers, form,
            AllowedOrigins(doc, applicationBase), maxInlineResponseBytes);
    }

    /// <summary>Generates a quoted Bash or PowerShell command without executing it.</summary>
    public static string Build(SwaggerHttpRequest request, bool powerShell = false)
    {
        string Quote(string value) => "'" + (powerShell ? value.Replace("'", "''") : value.Replace("'", "'\"'\"'")) + "'";
        var args = new List<string> { powerShell ? "curl.exe" : "curl", "--request", Quote(request.Method), Quote(request.Url) };
        foreach (var (name, value) in request.Headers)
            args.AddRange(["--header", Quote($"{name}: {value}")]);
        if (request.ContentType.Length > 0 && !request.ContentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            args.AddRange(["--header", Quote($"Content-Type: {request.ContentType}")]);
        if (request.ContentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var field in request.Form)
                args.AddRange([field.File ? "--form" : "--form-string", Quote(field.Name + "=" + (field.File ? "@" : "") + field.Value)]);
        }
        else if (request.ContentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var field in request.Form.Where(field => !field.File))
                args.AddRange(["--data-urlencode", Quote($"{field.Name}={field.Value}")]);
        }
        else if (request.Body is { } body)
            args.AddRange(["--data-raw", Quote(body)]);
        else if (request.Form.FirstOrDefault(field => field.File) is { } file)
            args.AddRange(["--data-binary", Quote("@" + file.Value)]);
        return string.Join(" ", args);
    }

    private static bool IsSecretHeader(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
}

