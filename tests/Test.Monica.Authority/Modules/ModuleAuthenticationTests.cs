using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Authority.Authentication.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Authority.Modules;

public sealed class ModuleAuthenticationTests
{
    private const string HOST_SECRET = "host-owned-signing-secret-used-only-by-tests";

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    public async Task CreateAsync_WhenOutsideDevelopmentAndSecretKeepsPlaceholder_ShouldFailCompositionWithGuidance(
        string environmentName)
    {
        var factory = new AuthenticationFactory(environmentName, secret: null);

        var act = () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Secret*placeholder*Development*AddAuthentication*");
    }

    [Fact]
    public async Task CreateAsync_WhenDevelopmentAndSecretKeepsPlaceholder_ShouldStart()
    {
        var factory = new AuthenticationFactory(Environments.Development, secret: null);

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        application.Services.GetRequiredService<IJwtAuthManager>().Should().NotBeNull();
    }

    [Fact]
    public async Task CreateAsync_WhenOutsideDevelopmentAndSecretIsHostOwned_ShouldStartWithConfiguredSecret()
    {
        var factory = new AuthenticationFactory(Environments.Production, HOST_SECRET);

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        application.Services.GetRequiredService<IOptions<ModuleAuthenticationOption>>().Value.Secret
            .Should().Be(HOST_SECRET);
    }

    private sealed class AuthenticationFactory(string environmentName, string? secret)
        : MonicaTestApplicationFactory<ModuleAuthenticationTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.EnvironmentName = environmentName;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            var authentication = builder.AddAuthentication();
            if (secret is not null)
            {
                authentication.Configure(options => options.Secret = secret);
            }
        }
    }
}
