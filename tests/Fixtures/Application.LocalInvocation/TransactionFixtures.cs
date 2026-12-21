using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Services;
using Monica.Core.Execution;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.ApplicationModel.Models;
using Monica.Modules;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Persistence.Services;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Monica.Testing.Persistence;
using Test.Monica.Application.Domains.Testing.Contracts;
using Test.Monica.Application.Domains.Testing.Requests;

namespace Test.Monica.Application;

internal class TransactionFactory(bool sharedConnection = true, bool application = true) : MonicaTestApplicationFactory<CommandHandlerCoordinate>
{
    protected override IEnumerable<System.Reflection.Assembly> TypeDiscoveryAssemblies =>
        [typeof(CommandHandlerStore).Assembly, typeof(global::ApplicationModel.Domain.DomainDeclaration).Assembly];

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
        if (application) builder.AddApplication();
        builder.AddAuthorization(auth => auth.AddPermissions("Testing", PermissionScope.Application, p => p.Read("Testing.Identity")));
        builder.AddTestingOperations<TransactionManifest>();
        builder.AddEventBus().UseNoOpDistributedEventBus();
        builder.AddRepository()
            .AddRepositoryDbContext<TransactionPrimaryContext>((_, options) => options.UseSqlite("Data Source=unused"))
            .AddRepositoryDbContext<TransactionSecondaryContext>((services, options) =>
            {
                if (sharedConnection) options.UseSqlite(services.GetRequiredService<TransactionPrimaryContext>().Database.GetDbConnection());
                else options.UseSqlite("Data Source=unused");
            })
            .AddInbox<TransactionPrimaryContext>()
            .AddOutbox<TransactionPrimaryContext>(options => options.EnableWorker = false);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.UseTestDatabase<TransactionPrimaryContext>();
        if (!sharedConnection) services.UseTestDatabase<TransactionSecondaryContext>();
        services.AddSingleton<TransactionLedger>();
        services.AddScoped<TransactionScope>();
        services.AddScoped<TransactionNoticeHandler>();
    }
}

public sealed class TransactionPrimaryContext(DbContextOptions<TransactionPrimaryContext> options, IServiceProvider services)
    : RepositoryDbContext<TransactionPrimaryContext>(options, services)
{
    public DbSet<OperationEntry> Entries => Set<OperationEntry>();
}

public sealed class TransactionSecondaryContext(DbContextOptions<TransactionSecondaryContext> options, IServiceProvider services)
    : RepositoryDbContext<TransactionSecondaryContext>(options, services)
{
    public DbSet<OperationEntry> Entries => Set<OperationEntry>();
}

public sealed class TransactionScope : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();
    public bool IsDisposed { get; private set; }
    public void Dispose() => IsDisposed = true;
}

public sealed class TransactionLedger
{
    public List<(TransactionScope Scope, CancellationToken Token)> ChildExecutions { get; } = [];
    public int ChildCalls { get; set; }
    public Guid ParentScope { get; set; }
    public Guid ChildScope { get; set; }
    public Guid GrandchildScope { get; set; }
    public Guid EventScope { get; set; }
    public string? ChildUser { get; set; }
    public bool ParentRestored { get; set; }
    public bool OriginalRejected { get; set; }
    public Exception? FailureAfterFlush { get; set; }
    public Func<Task>? AfterChildCommit { get; set; }
    public bool FailEvent { get; set; }
    public CancellationTokenSource? ChildCancellation { get; set; }
}

public sealed class CommandHandlerCoordinate(TransactionPrimaryContext db, TransactionScope scope, TransactionLedger ledger,
    IOrderingCommandApi commands, IOrderingQueryApi queries, IDistributedEventBus bus) : CommandHandler<IOrderingCommandApi>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(TransactionPrimaryContext)])]
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Coordinate")]
    public async Task<Result<TransactionReceipt>> CoordinateAsync(CommandCoordinate request, CancellationToken cancellationToken)
    {
        ledger.ParentScope = scope.Id;
        db.Entries.Add(new OperationEntry { Name = "parent" });
        var view = commands.WithTransaction(request.Independent ? ApiTransaction.Independent : ApiTransaction.Shared);
        var child = await view.TransactionChildAsync(new(request.FailChild), cancellationToken);
        ledger.ParentRestored = (await queries.TransactionScopeAsync(new(), cancellationToken)).Data == scope.Id;
        if (request.CallOriginalAfterView)
        {
            try { await commands.TransactionChildAsync(new(), cancellationToken); }
            catch (NotSupportedException) { ledger.OriginalRejected = true; }
        }
        if (ledger.FailureAfterFlush is { } failure)
        {
            await bus.PublishAsync(new TransactionCompleted(), cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            throw failure;
        }
        if (request.FailParent) throw new InvalidOperationException("Parent failed after its child.");
        // A returned child failure leaves its writes eligible for commit in either transaction mode.
        return Result.Success(new TransactionReceipt(scope.Id, child.Data?.ScopeId ?? Guid.Empty,
            child.Data?.GrandchildScopeId ?? Guid.Empty, child.Data?.User));
    }
}

public sealed class CommandHandlerTransactionChild(TransactionSecondaryContext db, TransactionScope scope,
    TransactionLedger ledger, IOrderingQueryApi queries, ICallerPrincipalResolver principal,
    IUnitOfWorkManager manager) : CommandHandler<IOrderingCommandApi>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(TransactionSecondaryContext)])]
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Child")]
    public async Task<Result<TransactionReceipt>> TransactionChildAsync(CommandTransactionChild request, CancellationToken cancellationToken)
    {
        ledger.ChildCalls++;
        ledger.ChildExecutions.Add((scope, cancellationToken));
        ledger.ChildScope = scope.Id;
        ledger.ChildUser = principal.Principal.Identity?.Name;
        ledger.GrandchildScope = (await queries.TransactionScopeAsync(new(), cancellationToken)).Data;
        db.Entries.Add(new OperationEntry { Name = "child" });
        await db.SaveChangesAsync(cancellationToken);
        if (ledger.AfterChildCommit is { } callback) manager.Current!.OnCommitted(callback);
        if (request.Fail) return Result.Failure<TransactionReceipt>("Child failed after flushing.");
        return Result.Success(new TransactionReceipt(scope.Id, Guid.Empty, ledger.GrandchildScope, ledger.ChildUser));
    }
}

public sealed class QueryHandlerTransactionScope(TransactionScope scope, TransactionLedger ledger) : QueryHandler<IOrderingQueryApi>
{
    [PublicHttp(ApiHttpMethod.Post, "test/Testing/transactions/Scope")]
    public async Task<Result<Guid>> TransactionScopeAsync(QueryTransactionScope request, CancellationToken cancellationToken)
    {
        if (request.Cancel)
        {
            await ledger.ChildCancellation!.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return Result.Success(scope.Id);
    }
}

[EventName("foreign.transaction.requested")]
public sealed record ForeignTransactionNotice;

[Outbox, EventName("transaction.completed")]
public sealed record TransactionCompleted;

[Inbox("transaction.receiver")]
public sealed class TransactionNoticeHandler(IOrderingCommandApi commands, IDistributedEventBus bus, TransactionScope scope, TransactionLedger ledger)
    : IDistributedEventHandler<ForeignTransactionNotice>
{
    [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(TransactionPrimaryContext)])]
    public async Task HandleEventAsync(ForeignTransactionNotice eventData, CancellationToken cancellationToken)
    {
        ledger.EventScope = scope.Id;
        var child = await commands.TransactionChildAsync(new(), cancellationToken);
        if (child.Status != ResultStatus.Ok) throw new InvalidOperationException("Child failed.");
        await bus.PublishAsync(new TransactionCompleted(), cancellationToken: cancellationToken);
        if (ledger.FailEvent) throw new InvalidOperationException("Receive failed after staging effects.");
    }
}
