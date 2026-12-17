using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Validation;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Application.Validation;

public sealed class RequestRejectionTests
{
    [Theory]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":\"valid\",\"quantity\":0}")]
    [InlineData("{\"quantity\":\"secret\"}")]
    public async Task Post_WhenFrameworkEndpointBindingOrValidationRejects_ShouldUseTypedEnvelope(string body)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ApiFactory().CreateAsync(cancellationToken: token);
        using var client = Client(host);
        using var response = await client.PostAsync("/ingress/minimal",
            new StringContent(body, Encoding.UTF8, "application/json"), token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(token);
        Assert.DoesNotContain("secret", text);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(400, document.RootElement.GetProperty("code").GetInt32());
        var error = document.RootElement.GetProperty("metadata").GetProperty("error");
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("traceId").GetString()));
        Assert.Contains(error.GetProperty("code").GetString(), new[] { "request.invalid", "validation.failed" });
    }

    [Fact]
    public async Task Post_WhenUnrelatedEndpointValidates_ShouldRetainProblemDetails()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ApiFactory().CreateAsync(cancellationToken: token);
        using var client = Client(host);
        using var response = await client.PostAsJsonAsync("/unrelated", new { name = (string?)null }, token);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(400, json.GetProperty("status").GetInt32());
        Assert.False(json.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task Get_WhenApplicationRejectsNestedInput_ShouldKeepFieldPathsAndCorrelation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new ApiFactory().CreateAsync(cancellationToken: token);
        using var client = Client(host);
        using var response = await client.GetAsync("/ingress/validation", token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        Assert.Equal(400, result.GetProperty("code").GetInt32());
        var error = result.GetProperty("metadata").GetProperty("error");
        Assert.Equal("validation.failed", error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("traceId").GetString()));
        var field = Assert.Single(error.GetProperty("fields").EnumerateArray());
        Assert.Equal("items[1].name", field.GetProperty("path").GetString());
        Assert.Equal("invalid", field.GetProperty("code").GetString());
        Assert.Equal("Name is required.", field.GetProperty("message").GetString());
    }

    private static HttpClient Client(MonicaTestApplication host) =>
        ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

    private sealed class ApiFactory : MonicaTestApplicationFactory<RequestRejectionTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) => builder.Services.AddValidation();

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddResultEnvelope().UseResultFieldNames(names => names.Status = "code");
            builder.AddApplication();
            builder.AddExceptionHandling().ConfigureEndpoints(context =>
                context.ApplicationBuilder.UseEndpoints(endpoints =>
                {
                    endpoints.MapGet("/ingress/validation", () => RejectInput()).WithMonicaEndpoint();
                    endpoints.MapPost("/ingress/minimal", (MinimalRequest request) => Result.Success().GetResponse())
                        .WithMonicaEndpoint();
                    endpoints.MapPost("/unrelated", (MinimalRequest request) => Microsoft.AspNetCore.Http.Results.Ok());
                }));
        }

        private static Result RejectInput() => throw new RequestValidationException(
        [
            new ValidationResult("Name is required.", ["Items[1].Name"])
        ]);
    }
}

public sealed record MinimalRequest([Required] string Name, [Range(1, 100)] int Quantity);
