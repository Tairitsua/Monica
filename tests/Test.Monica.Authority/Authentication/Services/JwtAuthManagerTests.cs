using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Authentication.Services;
using Monica.Authority.Authorization.Exceptions;
using Monica.Authority.Identity.Extensions;
using Monica.Authority.Identity.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Authority.Authentication.Services;

public sealed class JwtAuthManagerTests
{
    // Obvious placeholder: it signs tokens for the scenario host only.
    private const string TEST_SECRET = "test-only-jwt-signing-secret";
    private const int ACCESS_TOKEN_LIFETIME_MINUTES = 60;
    private const int REFRESH_TOKEN_LIFETIME_MINUTES = 120;
    private static readonly DateTime ISSUED_AT = new(2026, 1, 1, 4, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task GenerateTokens_WhenEarlierRefreshTokensHaveExpired_ShouldDropThemWhenIssuing()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);
        manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT.AddMinutes(1));
        manager.GenerateTokens("bob", ClaimsFor("bob"), ISSUED_AT.AddMinutes(2));
        manager.UsersRefreshTokensReadOnlyDictionary.Should().HaveCount(3);

        var issued = manager.GenerateTokens("carol", ClaimsFor("carol"),
            ISSUED_AT.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES + 3));

        manager.UsersRefreshTokensReadOnlyDictionary.Should().ContainSingle()
            .Which.Value.Username.Should().Be("carol");
        manager.UsersRefreshTokensReadOnlyDictionary.Should().ContainKey(issued.RefreshToken);
    }

    [Fact]
    public async Task GenerateTokens_WhenOtherRefreshTokensAreStillValid_ShouldKeepThem()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);
        manager.GenerateTokens("bob", ClaimsFor("bob"), ISSUED_AT.AddMinutes(1));

        manager.GenerateTokens("carol", ClaimsFor("carol"), ISSUED_AT.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES - 1));

        manager.UsersRefreshTokensReadOnlyDictionary.Values.Select(token => token.Username)
            .Should().BeEquivalentTo("alice", "bob", "carol");
    }

    [Fact]
    public async Task GenerateTokens_WhenCalledThroughAccessTokenIssuer_ShouldNotRegisterRefreshToken()
    {
        await using var application = await CreateApplicationAsync();
        var issuer = application.Services.GetRequiredService<IAccessTokenIssuer>();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();

        var accessToken = issuer.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);

        // The issuer contract is served by its own manager instance, so observe that instance's refresh-token store.
        issuer.Should().BeOfType<JwtAuthManager>()
            .Which.UsersRefreshTokensReadOnlyDictionary.Should().BeEmpty();
        var (principal, jwtToken) = manager.DecodeJwtToken(accessToken);
        principal.AsCurrentUser().Username.Should().Be("alice");
        jwtToken!.ValidTo.Should().Be(ISSUED_AT.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    public async Task GenerateTokens_WhenNowUsesAnyDateTimeKind_ShouldKeepTheAccessTokenWallClockAndStoreTheRefreshExpiryInUtc(
        DateTimeKind kind)
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var now = AtInstant(ISSUED_AT, kind);

        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), now);

        issued.ExpiresAt.Should().Be(now.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES));
        issued.ExpiresAt.Kind.Should().Be(kind);
        var (_, accessToken) = manager.DecodeJwtToken(issued.AccessToken);
        accessToken!.ValidTo.Should().Be(ISSUED_AT.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES));
        issued.RefreshTokenObj.ExpireAt.Should().Be(ISSUED_AT.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES));
        issued.RefreshTokenObj.ExpireAt.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task GenerateTokens_WhenNowIsOmitted_ShouldKeepTheLocalWallClockAndStoreTheRefreshExpiryInUtc()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var before = DateTime.Now.AddSeconds(-5);

        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"));

        issued.ExpiresAt.Kind.Should().Be(DateTimeKind.Local);
        issued.ExpiresAt.Should().BeOnOrAfter(before.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES))
            .And.BeOnOrBefore(DateTime.Now.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES));
        issued.RefreshTokenObj.ExpireAt.Kind.Should().Be(DateTimeKind.Utc);
        issued.RefreshTokenObj.ExpireAt.Should()
            .BeOnOrAfter(before.ToUniversalTime().AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES))
            .And.BeOnOrBefore(DateTime.UtcNow.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES));
    }

    [Theory]
    [InlineData(DateTimeKind.Local, DateTimeKind.Utc, 1)]
    [InlineData(DateTimeKind.Utc, DateTimeKind.Local, 1)]
    [InlineData(DateTimeKind.Unspecified, DateTimeKind.Local, 1)]
    [InlineData(DateTimeKind.Local, DateTimeKind.Utc, REFRESH_TOKEN_LIFETIME_MINUTES + 1)]
    [InlineData(DateTimeKind.Utc, DateTimeKind.Local, REFRESH_TOKEN_LIFETIME_MINUTES + 1)]
    public async Task Refresh_WhenIssueAndRefreshTimesUseDifferentKinds_ShouldCompareAbsoluteInstants(
        DateTimeKind issueKind,
        DateTimeKind refreshKind,
        int minutesAfterIssue)
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), AtInstant(ISSUED_AT, issueKind));
        var refreshAt = AtInstant(ISSUED_AT.AddMinutes(minutesAfterIssue), refreshKind);

        var act = () => manager.Refresh(issued.RefreshToken, issued.AccessToken, refreshAt);

        if (minutesAfterIssue > REFRESH_TOKEN_LIFETIME_MINUTES)
        {
            act.Should().Throw<AuthorizationException>()
                .Which.Type.Should().Be(AuthorizationException.ExceptionType.RefreshTokenExpired);
        }
        else
        {
            act().AccessToken.Should().NotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public async Task RemoveExpiredRefreshTokens_WhenNowUsesAnotherKind_ShouldCompareAbsoluteInstants(DateTimeKind kind)
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);

        manager.RemoveExpiredRefreshTokens(AtInstant(ISSUED_AT.AddMinutes(1), kind));

        manager.UsersRefreshTokensReadOnlyDictionary.Should().ContainKey(issued.RefreshToken);

        manager.RemoveExpiredRefreshTokens(AtInstant(ISSUED_AT.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES + 1), kind));

        manager.UsersRefreshTokensReadOnlyDictionary.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_WhenRefreshTokenIsUnknown_ShouldReportRefreshTokenExpired()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);

        var act = () => manager.Refresh("unknown-refresh-token-placeholder", issued.AccessToken, ISSUED_AT.AddMinutes(1));

        act.Should().Throw<AuthorizationException>()
            .Which.Type.Should().Be(AuthorizationException.ExceptionType.RefreshTokenExpired);
    }

    [Fact]
    public async Task Refresh_WhenAccessTokenBelongsToAnotherUser_ShouldReportRefreshTokenExpired()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);
        var bobToken = manager.GenerateTokens("bob", ClaimsFor("bob"), ISSUED_AT);

        var act = () => manager.Refresh(issued.RefreshToken, bobToken.AccessToken, ISSUED_AT.AddMinutes(1));

        act.Should().Throw<AuthorizationException>()
            .Which.Type.Should().Be(AuthorizationException.ExceptionType.RefreshTokenExpired);
    }

    [Fact]
    public async Task Refresh_WhenRefreshTokenHasExpired_ShouldReportRefreshTokenExpired()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);

        var act = () => manager.Refresh(issued.RefreshToken, issued.AccessToken,
            ISSUED_AT.AddMinutes(REFRESH_TOKEN_LIFETIME_MINUTES + 1));

        act.Should().Throw<AuthorizationException>()
            .Which.Type.Should().Be(AuthorizationException.ExceptionType.RefreshTokenExpired);
    }

    [Fact]
    public async Task Refresh_WhenAccessTokenIsSignedWithAnotherAlgorithm_ShouldRejectIt()
    {
        await using var application = await CreateApplicationAsync();
        var manager = application.Services.GetRequiredService<IJwtAuthManager>();
        var options = application.Services.GetRequiredService<IOptions<ModuleAuthenticationOption>>().Value;
        var issued = manager.GenerateTokens("alice", ClaimsFor("alice"), ISSUED_AT);
        var sha384Token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            options.Issuer,
            options.Audience,
            ClaimsFor("alice"),
            expires: ISSUED_AT.AddMinutes(ACCESS_TOKEN_LIFETIME_MINUTES),
            signingCredentials: new SigningCredentials(options.SecurityKey, SecurityAlgorithms.HmacSha384Signature)));

        var act = () => manager.Refresh(issued.RefreshToken, sha384Token, ISSUED_AT.AddMinutes(1));

        act.Should().Throw<SecurityTokenException>();
    }

    private static Claim[] ClaimsFor(string username)
    {
        return
        [
            new(AuthorityClaimTypes.Username, username),
            new(AuthorityClaimTypes.UserId, $"user-{username}"),
        ];
    }

    /// <summary>
    /// Expresses one UTC instant with the requested <see cref="DateTimeKind"/>, treating an unspecified value as
    /// local time the same way the runtime does.
    /// </summary>
    private static DateTime AtInstant(DateTime utcInstant, DateTimeKind kind)
    {
        return kind switch
        {
            DateTimeKind.Local => utcInstant.ToLocalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(utcInstant.ToLocalTime(), DateTimeKind.Unspecified),
            _ => utcInstant,
        };
    }

    private static async Task<MonicaTestApplication> CreateApplicationAsync()
    {
        var factory = new AuthenticationFactory(options =>
        {
            options.Secret = TEST_SECRET;
            options.AccessTokenExpiration = ACCESS_TOKEN_LIFETIME_MINUTES;
            options.RefreshTokenExpiration = REFRESH_TOKEN_LIFETIME_MINUTES;
        });
        return await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed class AuthenticationFactory(Action<ModuleAuthenticationOption> configure)
        : MonicaTestApplicationFactory<JwtAuthManagerTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder) => builder.AddAuthentication(configure);
    }
}
