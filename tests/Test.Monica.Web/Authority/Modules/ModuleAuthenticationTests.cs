using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Authority.Authentication.Abstractions;
using Monica.Core.Authorization.Exceptions;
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
    public async Task Issue_WhenOnlyAccessIsRequested_ShouldReportTheSignedUtcWindowWithoutRequiringASessionId()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var factory = new AuthenticationFactory(Environments.Development, clock: new ControllableTimeProvider(now));
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var issued = app.Services.GetRequiredService<IAccessTokenIssuer>().Issue([new("permission", "read")]);
        Assert.Equal(now, issued.IssuedAt);
        Assert.Equal(now.AddHours(1), issued.ExpiresAt);
        Assert.Equal(issued.ExpiresAt.UtcDateTime, new JwtSecurityTokenHandler().ReadJwtToken(issued.Token).ValidTo);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        Assert.Throws<AuthorizationException>(() => sessions.Issue([]));
        Assert.Throws<AuthorizationException>(() => sessions.Issue([.. Claims("1"), new(AuthorityClaimTypes.UserId, "2")]));
    }

    private static Claim[] Claims(string id) => [new(AuthorityClaimTypes.UserId, id), new(AuthorityClaimTypes.Username, "same")];
    private static Task<Claim[]?> Reload(string id, CancellationToken _) => Task.FromResult<Claim[]?>(Claims(id));

    [Fact]
    public async Task Refresh_AfterAccessExpiry_ShouldReloadGrantsAndConsumeTheOldSession()
    {
        var clock = new ControllableTimeProvider(DateTimeOffset.UtcNow.AddHours(-2));
        var factory = new AuthenticationFactory(Environments.Development, o => o.RefreshTokenExpiration = 180, clock);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        var initial = sessions.Issue([.. Claims("one"), new("permission", "old")]);
        clock.Advance(TimeSpan.FromHours(2));
        var next = await sessions.RefreshAsync(initial.RefreshToken, initial.AccessToken, (id, ct) =>
        {
            Assert.Equal("one", id);
            Assert.Equal(TestContext.Current.CancellationToken, ct);
            return Task.FromResult<Claim[]?>([.. Claims(id), new("permission", "new")]);
        }, TestContext.Current.CancellationToken);
        Assert.Equal(DateTimeKind.Utc, next.ExpiresAt.Kind);
        Assert.NotEqual(initial.RefreshToken, next.RefreshToken);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(next.AccessToken);
        Assert.Equal("new", Assert.Single(jwt.Claims, claim => claim.Type == "permission").Value);
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(initial.RefreshToken, initial.AccessToken, Reload, TestContext.Current.CancellationToken));
        await sessions.RefreshAsync(next.RefreshToken, next.AccessToken, Reload, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Refresh_ShouldRejectWrongSubjectInvalidSignatureUnavailableAccountAndExactExpiry()
    {
        var clock = new ControllableTimeProvider(DateTimeOffset.UtcNow);
        var factory = new AuthenticationFactory(Environments.Development, o => o.RefreshTokenExpiration = 2, clock);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        var first = sessions.Issue(Claims("one"));
        var other = sessions.Issue(Claims("two"));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(first.RefreshToken, other.AccessToken,
            (_, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(first.RefreshToken, "bad",
            (_, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(first.RefreshToken, first.AccessToken,
            (_, _) => Task.FromResult<Claim[]?>(Claims("two")), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(first.RefreshToken, first.AccessToken,
            (_, _) => Task.FromResult<Claim[]?>(null), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(first.RefreshToken, first.AccessToken, Reload, TestContext.Current.CancellationToken));
        clock.Advance(TimeSpan.FromMinutes(2));
        await Assert.ThrowsAsync<AuthorizationException>(() => sessions.RefreshAsync(other.RefreshToken, other.AccessToken,
            (_, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Refresh_WhenTheApplicationLookupIsCancelledOrFails_ShouldAllowRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new AuthenticationFactory(Environments.Development).CreateAsync(cancellationToken: ct);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        var pair = sessions.Issue(Claims("one"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Assert.ThrowsAsync<OperationCanceledException>(() => sessions.RefreshAsync(pair.RefreshToken, pair.AccessToken,
            (id, token) =>
            {
                cancellation.Cancel();
                return Reload(id, token);
            }, cancellation.Token));
        await Assert.ThrowsAsync<TimeoutException>(() => sessions.RefreshAsync(pair.RefreshToken, pair.AccessToken,
            (_, _) => throw new TimeoutException(), ct));
        await sessions.RefreshAsync(pair.RefreshToken, pair.AccessToken, Reload, ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresh_WhenAnotherRequestWinsDuringReload_ShouldNeverResurrectTheSession(bool logout)
    {
        var factory = new AuthenticationFactory(Environments.Development);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sessions = app.Services.GetRequiredService<IJwtAuthManager>();
        var initial = sessions.Issue(Claims("one"));
        var other = sessions.Issue(Claims("two"));
        var loading = new TaskCompletionSource<Claim[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = sessions.RefreshAsync(initial.RefreshToken, initial.AccessToken, (_, _) => loading.Task, TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        if (logout) sessions.RevokeAll("one");
        else await sessions.RefreshAsync(initial.RefreshToken, initial.AccessToken, Reload, TestContext.Current.CancellationToken);
        loading.SetResult(Claims("one"));
        await Assert.ThrowsAsync<AuthorizationException>(() => pending);
        await sessions.RefreshAsync(other.RefreshToken, other.AccessToken, Reload, TestContext.Current.CancellationToken);
    }

    private sealed class AuthenticationFactory(
        string environmentName,
        Action<ModuleAuthenticationOption>? configure = null, TimeProvider? clock = null)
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
            builder.AddAuthentication(configure);
        }
    }
}
