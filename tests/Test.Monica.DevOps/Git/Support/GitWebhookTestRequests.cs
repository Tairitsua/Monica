using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Monica.Modules;

namespace Test.Monica.DevOps.Git.Support;

// Scenario-owned webhook inputs: minimal push payloads, HMAC signatures, and in-memory requests.
internal static class GitWebhookTestRequests
{
    public const string GitHubSecret = "github-webhook-secret";
    public const string GitLabToken = "gitlab-webhook-token";
    public const string RemoteUrl = "https://example.invalid/repository.git";

    public const string GitHubPushPayload =
        """{"ref":"refs/heads/main","repository":{"clone_url":"https://example.invalid/repository.git"}}""";

    public const string GitLabPushPayload =
        """{"ref":"refs/heads/main","project":{"git_http_url":"https://example.invalid/repository.git"}}""";

    public static string Sign(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return $"sha256={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    public static IOptions<ModuleGitOption> CreateOptions(string? gitHubSecret = null, string? gitLabToken = null) =>
        Options.Create(new ModuleGitOption
        {
            GitHubWebhook = { Secret = gitHubSecret },
            GitLabWebhook = { Token = gitLabToken }
        });

    public static HttpRequest CreateRequest(string payload, params (string Name, string? Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        var requestHeaders = context.Request.Headers;
        foreach (var (name, value) in headers)
        {
            if (value is not null)
            {
                requestHeaders.Append(name, value);
            }
        }

        return context.Request;
    }

    public static HttpRequestMessage CreatePostRequest(string routeSegment, string payload,
        params (string Name, string? Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/git/webhooks/{routeSegment}")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        foreach (var (name, value) in headers)
        {
            if (value is not null)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return request;
    }
}
