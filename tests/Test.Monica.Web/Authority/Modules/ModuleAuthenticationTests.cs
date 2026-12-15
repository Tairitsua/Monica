using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Authority.Authentication.Abstractions;
using Monica.Core.Authorization.Exceptions;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Testing.Time;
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

    [Fact]
    public async Task GenerateTokens_WhenOnlyAccessIsRequested_ShouldReuseSystemIdentityWithoutRefreshSessions()
    {
        var clock = new ControllableTimeProvider(DateTimeOffset.UtcNow);
        var factory = new AuthenticationFactory(Environments.Development, clock: clock);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var users = app.Services.GetRequiredService<ISystemUserManager>();
        var issuer = app.Services.GetRequiredService<IAccessTokenIssuer>();
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();

        issuer.Should().BeSameAs(sessions);
        var issued = users.GetTokenOfCurSystemUser();
        clock.Advance(TimeSpan.FromMinutes(29));
        users.GetTokenOfSystemUser(EDefaultSystemUser.System).Should().Be(issued);
        clock.Advance(TimeSpan.FromMinutes(1));
        users.GetTokenOfCurSystemUser().Should().NotBe(issued);

        var access = issuer.GenerateTokens("test", [new(AuthorityClaimTypes.Username, "test")]);
        sessions.DecodeJwtToken(access).Item1.Identity!.Name.Should().Be("test");
        sessions.UsersRefreshTokensReadOnlyDictionary.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_WhenAtExpiry_ShouldRejectBeforeSweepAndKeepOtherUsers()
    {
        var factory = new AuthenticationFactory(Environments.Development, options => options.RefreshTokenExpiration = 2);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        var now = DateTime.UtcNow;
        var first = sessions.GenerateTokens("first", [new(AuthorityClaimTypes.Username, "first")], now.ToLocalTime());
        var second = sessions.GenerateTokens("second", [new(AuthorityClaimTypes.Username, "second")], now.AddMinutes(1));

        first.ExpiresAt.Kind.Should().Be(DateTimeKind.Utc);
        first.RefreshTokenObj.ExpireAt.Kind.Should().Be(DateTimeKind.Utc);
        first.RefreshTokenObj.ExpireAt.Should().Be(now.AddMinutes(2));
        var expired = () => sessions.Refresh(first.RefreshToken, first.AccessToken, now.AddMinutes(2));
        expired.Should().Throw<AuthorizationException>();

        var renewed = sessions.Refresh(second.RefreshToken, second.AccessToken, now.AddMinutes(2).ToLocalTime());
        sessions.UsersRefreshTokensReadOnlyDictionary.Keys.Should().BeEquivalentTo([second.RefreshToken, renewed.RefreshToken]);
        sessions.RemoveRefreshTokenByUsername("second");
        sessions.UsersRefreshTokensReadOnlyDictionary.Should().BeEmpty();
    }

    [Fact]
    public async Task ConfigSystemUser_WhenHostSuppliesAccounts_ShouldReplaceTheDefaultCatalog()
    {
        var factory = new AuthenticationFactory(Environments.Development, customAccounts: true);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var users = app.Services.GetRequiredService<ISystemUserManager>();
        var accounts = users.GetAllSystemUserInfos().ToArray();

        Assert.Equal(2, accounts.Length);
        Assert.Equal(2, accounts.Select(account => account.UserId).Distinct().Count());
        Assert.Equal("Worker", users.GetCurSystemUserPrinciple().Identity!.Name);
        Assert.Equal(users.GetTokenOfSystemUser(Account.Worker), users.GetTokenOfCurSystemUser());
    }

    private enum Account { Worker, Reader }

    private sealed class AuthenticationFactory(
        string environmentName,
        Action<ModuleAuthenticationOption>? configure = null, TimeProvider? clock = null, bool customAccounts = false)
        : MonicaTestApplicationFactory<ModuleAuthenticationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Authority");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.EnvironmentName = environmentName;
            if (clock is not null) builder.Services.AddSingleton(clock);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            var registration = builder.AddAuthentication(configure);
            if (customAccounts) registration.ConfigSystemUser(Account.Worker);
        }
    }
}
