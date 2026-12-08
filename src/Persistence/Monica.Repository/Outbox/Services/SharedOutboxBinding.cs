using Microsoft.EntityFrameworkCore;
using Monica.Repository.Outbox.Models;

namespace Monica.Repository.Outbox.Services;

internal sealed record DeclaredOutboxStore(string Key);

/// <summary>Checks a writer's already-used model and connection before its transaction can commit an unreachable row.</summary>
internal sealed class SharedOutboxBinding<TStoreContext>(IDbContextFactory<TStoreContext> factory)
    where TStoreContext : DbContext
{
    private OutboxStoreIdentity? _target;
    private object? _targetLock;

    public void ObserveStore(TStoreContext store)
        => Interlocked.CompareExchange(ref _target, GetMapping(store), null);

    public void ValidateWriter(DbContext writer)
    {
        if (GetMapping(writer) != LazyInitializer.EnsureInitialized(ref _target, ref _targetLock, GetTarget))
            throw new InvalidOperationException($"Outbox writer '{writer.GetType().Name}' and declared store '{typeof(TStoreContext).Name}' map to different physical stores.");
    }

    private OutboxStoreIdentity GetTarget()
    {
        using var context = factory.CreateDbContext();
        return GetMapping(context);
    }

    private static OutboxStoreIdentity GetMapping(DbContext context)
    {
        var connection = context.Database.GetDbConnection();
        var model = context.Model.FindEntityType(typeof(OutboxMessage))!;
        var schema = model.GetSchema() ?? string.Empty;
        var provider = context.Database.ProviderName!;
        if (schema.Length == 0 && (provider.Contains("Npgsql", StringComparison.Ordinal) || provider.Contains("Gauss", StringComparison.Ordinal)))
            throw new InvalidOperationException("A declared PostgreSQL or GaussDB Outbox requires an explicit schema on the writers and the store.");
        return OutboxStoreIdentity.FromConnection(provider, connection, schema, model.GetTableName()!);
    }
}
