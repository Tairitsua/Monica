using System.Collections.Concurrent;
using System.Security.Claims;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Testing.Time;
using Xunit;

namespace Test.Monica.Authority.Identity.Services;

public sealed class SystemUserManagerTests
{
    // Obvious placeholder: it signs tokens for the scenario host only.
    private const string TEST_SECRET = "test-only-jwt-signing-secret";
    private static readonly DateTimeOffset NOW = new(2026, 1, 1, 4, 0, 0, TimeSpan.Zero);

    private enum TestSystemUser
    {
        First,
        Second,
    }

    [Theory]
    [InlineData(60, 29, 31)]
    [InlineData(10, 4, 6)]
    public async Task GetTokenOfCurSystemUser_WhenTheRemainingLifetimeDropsToHalf_ShouldIssueANewToken(
        int lifetimeMinutes,
        int reuseAfterMinutes,
        int renewAfterMinutes)
    {
        var issuer = new CountingAccessTokenIssuer();
        var clock = new ControllableTimeProvider(NOW);
        await using var application = await CreateApplicationAsync(issuer, clock, lifetimeMinutes);
        var manager = application.Services.GetRequiredService<ISystemUserManager>();
        var username = manager.GetSystemUserInfo(TestSystemUser.First).Username;

        var first = manager.GetTokenOfCurSystemUser();
        clock.Advance(TimeSpan.FromMinutes(reuseAfterMinutes));
        var reused = manager.GetTokenOfCurSystemUser();
        clock.Advance(TimeSpan.FromMinutes(renewAfterMinutes - reuseAfterMinutes));
        var renewed = manager.GetTokenOfCurSystemUser();

        reused.Should().Be(first);
        renewed.Should().NotBe(first);
        (string Username, DateTime? Now)[] expected =
        [
            (username, NOW.UtcDateTime),
            (username, NOW.AddMinutes(renewAfterMinutes).UtcDateTime),
        ];
        issuer.Requests.Should().Equal(expected);
    }

    [Fact]
    public async Task GetTokenOfSystemUser_WhenAnotherSystemUserIsRequested_ShouldIssueItsOwnToken()
    {
        var issuer = new CountingAccessTokenIssuer();
        var clock = new ControllableTimeProvider(NOW);
        await using var application = await CreateApplicationAsync(issuer, clock);
        var manager = application.Services.GetRequiredService<ISystemUserManager>();

        var first = manager.GetTokenOfSystemUser(TestSystemUser.First);
        var second = manager.GetTokenOfSystemUser(TestSystemUser.Second);
        var current = manager.GetTokenOfCurSystemUser();

        current.Should().Be(first);
        second.Should().NotBe(first);
        issuer.Requests.Select(request => request.Username).Should().Equal("First", "Second");
    }

    [Fact]
    public async Task GetTokenOfCurSystemUser_WhenCalledConcurrently_ShouldHandOutIssuedTokensAndSettleOnOne()
    {
        var issuer = new CountingAccessTokenIssuer();
        var clock = new ControllableTimeProvider(NOW);
        await using var application = await CreateApplicationAsync(issuer, clock);
        var manager = application.Services.GetRequiredService<ISystemUserManager>();

        var handedOut = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => manager.GetTokenOfCurSystemUser())));

        handedOut.Should().OnlyContain(token => issuer.Tokens.Contains(token));
        var settled = manager.GetTokenOfCurSystemUser();
        issuer.Tokens.Count.Should().Be(handedOut.Distinct().Count());
        handedOut.Should().Contain(settled);
    }

    private static async Task<MonicaTestApplication> CreateApplicationAsync(
        IAccessTokenIssuer issuer,
        TimeProvider clock,
        int accessTokenLifetimeMinutes = 60)
    {
        var factory = new SystemUserFactory(accessTokenLifetimeMinutes);
        return await factory.CreateAsync(
            scenario =>
            {
                scenario.With<IAccessTokenIssuer>(issuer);
                scenario.With<TimeProvider>(clock);
            },
            TestContext.Current.CancellationToken);
    }

    private sealed class SystemUserFactory(int accessTokenLifetimeMinutes)
        : MonicaTestApplicationFactory<SystemUserManagerTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder) => builder
            .AddAuthentication(options =>
            {
                options.Secret = TEST_SECRET;
                options.AccessTokenExpiration = accessTokenLifetimeMinutes;
            })
            .ConfigSystemUser(TestSystemUser.First);
    }

    private sealed class CountingAccessTokenIssuer : IAccessTokenIssuer
    {
        private int _issued;

        public ConcurrentQueue<(string Username, DateTime? Now)> Requests { get; } = [];

        public ConcurrentQueue<string> Tokens { get; } = [];

        public string GenerateTokens(string username, Claim[] claims, DateTime? now = null)
        {
            var token = $"access-token-{Interlocked.Increment(ref _issued)}";
            Requests.Enqueue((username, now));
            Tokens.Enqueue(token);
            return token;
        }
    }
}
