using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Application.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Application.Invocation.Models;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;
using Monica.Testing.Persistence;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Contracts;
using Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;

namespace Test.Monica.Application;

internal class InvocationTestApplicationFactory : MonicaTestApplicationFactory<CommandHandlerStore>
{
    internal bool AllowAnonymousIdentity { get; init; }
    internal bool RequireIdentityResource { get; init; }

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
        builder.AddApplication();
        builder.AddAuthorization(options =>
        {
            options.AddPermissions("Testing", PermissionScope.Application, p =>
            {
                var identity = p.Read("Testing.Identity");
                if (RequireIdentityResource) identity.RequiresResource<QueryIdentity>();
            });
            if (AllowAnonymousIdentity) options.For("Testing.Identity").AllowAnonymous();
            else options.For("Testing.Identity").RequirePolicy("use");
        });
        builder.AddApiClient().ConfigDomainInfoProvider(new TestingRpcDomains()).UseLocalTransport();
        builder.AddWebApi();
        builder.ConfigureApplication(options => options.DebugMode = true);
        builder.AddRepository().AddRepositoryDbContext<OperationDbContext>((_, options) => options.UseSqlite("Data Source=unused"));
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.UseTestDatabase<OperationDbContext>();
        services.AddSingleton<ScopeLedger>();
        services.AddScoped<OperationLease>();
        services.AddAuthorization(options => options.AddPolicy("use", policy => policy.RequireAuthenticatedUser().RequireClaim("can-use", "yes")));
        services.AddAuthentication(options => options.DefaultAuthenticateScheme = "test")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("test", _ => { });
    }

    internal static ClaimsPrincipal Principal(string name, bool allowed = true) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, name), new Claim("can-use", allowed ? "yes" : "no")], "test"));
}

public sealed class ScopeLedger
{
    public ConcurrentDictionary<Guid, bool> Disposed { get; } = new();
    private int _arrivals;
    private readonly TaskCompletionSource _peers = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _arrivals) == 2) _peers.TrySetResult();
        return _peers.Task.WaitAsync(cancellationToken);
    }
}

public sealed class OperationLease(ScopeLedger ledger) : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();
    public void Dispose() => ledger.Disposed[Id] = true;
}

public sealed class OperationEntry : Entity<int>
{
    public string Name { get; set; } = "";
}

public sealed class OperationDbContext(DbContextOptions<OperationDbContext> options, ICachedServiceProvider provider)
    : RepositoryDbContext<OperationDbContext>(options, provider)
{
    public DbSet<OperationEntry> Entries => Set<OperationEntry>();
}

[Authorize(Policy = "use")]
public sealed class CommandHandlerStore(OperationDbContext db, OperationLease lease, ITestingQueryApi queries, ITestingCommandApi commands,
    ICallerPrincipalResolver principal) : ApplicationRequestHandler<CommandStore, Result<OperationReceipt>>
{
    public override async Task<Result<OperationReceipt>> Handle(CommandStore request, CancellationToken cancellationToken)
    {
        var nested = await queries.Identity(new QueryIdentity(), cancellationToken);
        db.Entries.Add(new OperationEntry { Name = request.Name });
        await db.SaveChangesAsync(cancellationToken);
        if (request.CallNested)
        {
            var inner = await commands.Store(new CommandStore(request.Name + "-nested", request.Fail), cancellationToken);
            return Result.Success(new OperationReceipt(lease.Id, principal.Principal.Identity?.Name, inner.Data!.ScopeId));
        }
        if (request.Fail) throw new InvalidOperationException("private database failure");
        return Result.Success(new OperationReceipt(lease.Id, principal.Principal.Identity?.Name, nested.Data!.ScopeId));
    }
}

[RequirePermission("Testing.Identity")]
public sealed class QueryHandlerIdentity(OperationLease lease, ICallerPrincipalResolver principal, ScopeLedger ledger)
    : ApplicationRequestHandler<QueryIdentity, Result<OperationReceipt>>
{
    public override async Task<Result<OperationReceipt>> Handle(QueryIdentity request, CancellationToken cancellationToken)
    {
        if (request.WaitForPeer) await ledger.WaitAsync(cancellationToken);
        return Result.Success(new OperationReceipt(lease.Id, principal.Principal.Identity?.Name));
    }
}

internal sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
        Request.Headers["X-Test-User"].FirstOrDefault() is { } user
            ? AuthenticateResult.Success(new AuthenticationTicket(InvocationTestApplicationFactory.Principal(user), Scheme.Name))
            : AuthenticateResult.NoResult());
}

[Flags]
internal enum TestingDomains { None = 0, Testing = 1 }
internal sealed class TestingRpcDomains : IApiClientDomainInfoProvider
{
    public object GetDependencyDomains() => TestingDomains.Testing;
    public ApiServiceDescriptor GetDomain(Enum domain) => throw new NotSupportedException("Local calls need no network destination.");
}
