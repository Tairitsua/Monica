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
        var factory = new AuthenticationFactory(environmentName);

        var act = () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Secret*placeholder*Development*AddAuthentication*");
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Production", "")]
    [InlineData("Development", " \t ")]
    [InlineData("Production", "sample-\u00e9")]
    [InlineData("Production", "sample-key\0")]
    public async Task CreateAsync_WhenSecretFormatIsInvalid_ShouldFailCompositionWithGuidance(
        string environmentName,
        string? secret)
    {
        var factory = new AuthenticationFactory(environmentName, options => options.Secret = secret!);

        var act = () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var failure = await act.Should().ThrowAsync<Exception>();

        failure.WithInnerException<InvalidOperationException>()
            .WithMessage("*Secret*non-blank ASCII*AddAuthentication*");
    }

    [Fact]
    public async Task CreateAsync_WhenDevelopmentAndSecretKeepsPlaceholder_ShouldStart()
    {
        var factory = new AuthenticationFactory(Environments.Development);

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        application.Services.GetRequiredService<IJwtAuthManager>().Should().NotBeNull();
    }

    [Fact]
    public async Task CreateAsync_WhenOutsideDevelopmentAndSecretIsHostOwned_ShouldStartWithConfiguredSecret()
    {
        var factory = new AuthenticationFactory(
            Environments.Production, options => options.Secret = HOST_SECRET);

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        application.Services.GetRequiredService<IOptions<ModuleAuthenticationOption>>().Value.Secret
            .Should().Be(HOST_SECRET);
    }

    private sealed class AuthenticationFactory(
        string environmentName,
        Action<ModuleAuthenticationOption>? configure = null)
        : MonicaTestApplicationFactory<ModuleAuthenticationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Authority");

        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.EnvironmentName = environmentName;

        protected override void ConfigureMonica(IMonicaBuilder builder) =>
            builder.AddAuthentication(configure);
    }
}
