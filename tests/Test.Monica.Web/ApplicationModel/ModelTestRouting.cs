using Microsoft.Extensions.Http;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Test.Monica.ApplicationModel;

internal static class ModelTestRouting
{
    internal static void AddTestRouting(this IMonicaBuilder builder)
    {
        builder.AddApplicationInvocation();
        builder.AddApiClient().ConfigHttpClientRegisterProvider<Destination>();
    }

    private sealed class Destination : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId)
        {
            options.HttpClientActions.Add(client => client.BaseAddress = new Uri($"https://{appId}.invalid/"));
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = new Unavailable());
        }
    }

    private sealed class Unavailable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }
}
