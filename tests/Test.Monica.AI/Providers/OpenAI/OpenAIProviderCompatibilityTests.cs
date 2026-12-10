using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Monica.AI.Models;
using Monica.AI.Providers;
using Monica.AI.Providers.OpenAI;
using Monica.AI.Services;
using Test.Monica.AI.Support;

namespace Test.Monica.AI.Providers.OpenAI;

public sealed class OpenAIProviderCompatibilityTests
{
    [Theory]
    [InlineData(OpenAIProviderApiMode.Chat)]
    [InlineData(OpenAIProviderApiMode.Responses)]
    public void GetChatClient_WhenUsingInstalledSdk_ShouldConstructBothProtocolAdapters(OpenAIProviderApiMode mode)
    {
        // Exercise the production switch: a Responses SDK type mismatch can also break its Chat branch at JIT time.
        using var provider = new OpenAIProvider(new OpenAIProviderOptions
        {
            ApiKey = "compatibility-test-key", BaseUrl = "https://model.example/v1", ApiMode = mode,
            DefaultModel = "test-model", Models = [new LLMModelInfo { ModelName = "test-model" }]
        }, new AIModelCatalog());

        var client = provider.GetChatClient();

        client.Should().NotBeNull();
        provider.GetChatClient().Should().BeSameAs(client);
    }

    [Fact]
    public async Task GetResponseAsync_WhenTheRequestContainsImages_ShouldSupplyDefaultDetailAndReadCachedUsage()
    {
        string? payload = null;
        await using var endpoint = new LoopbackModelEndpoint(async (request, ct) =>
        {
            using var reader = new StreamReader(request.InputStream);
            payload = await reader.ReadToEndAsync(ct);
            return (200, """
                {"id":"resp_image","object":"response","model":"test-model","created_at":1,"status":"completed",
                 "output":[{"id":"msg_image","type":"message","role":"assistant","status":"completed",
                            "content":[{"type":"output_text","text":"image received","annotations":[]}]}],
                 "usage":{"input_tokens":150,"input_tokens_details":{"cached_tokens":100},
                          "output_tokens":4,"output_tokens_details":{"reasoning_tokens":0},"total_tokens":154}}
                """);
        });
        using var provider = new OpenAIProvider(new OpenAIProviderOptions
        {
            ApiKey = "compatibility-test-key", BaseUrl = endpoint.BaseUrl, ApiMode = OpenAIProviderApiMode.Responses,
            DefaultModel = "test-model", Models = [new LLMModelInfo { ModelName = "test-model", SupportsImage = true }]
        }, new AIModelCatalog());
        var image = new DataContent(new byte[] { 1, 2, 3 }, "image/png");
        var explicitDetail = new UriContent(new Uri("https://example.com/photo.png"), "image/png")
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["detail"] = "low" }
        };

        var response = await provider.GetChatClient().GetResponseAsync(
            [new ChatMessage(ChatRole.User, [new TextContent("Inspect"), image, explicitDetail])],
            cancellationToken: TestContext.Current.CancellationToken);

        using var sent = JsonDocument.Parse(payload!);
        var parts = sent.RootElement.GetProperty("input")[0].GetProperty("content");
        parts[0].TryGetProperty("detail", out _).Should().BeFalse();
        parts[1].GetProperty("type").GetString().Should().Be("input_image");
        parts[1].GetProperty("detail").GetString().Should().Be("auto");
        parts[2].GetProperty("detail").GetString().Should().Be("low");
        image.AdditionalProperties.Should().BeNull();
        response.Usage!.CachedInputTokenCount.Should().Be(100);
    }
}
