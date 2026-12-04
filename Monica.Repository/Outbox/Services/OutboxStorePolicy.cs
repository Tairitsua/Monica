using System.Data.Common;
using Monica.Locker.Leases;
using Monica.Repository.Outbox.Models;

namespace Monica.Repository.Outbox.Services;

// Values are compared only, never included in diagnostics (endpoints may contain environment details).
internal sealed record OutboxStoreIdentity(string Provider, string DataSource, string Database, string Schema, string Table)
{
    internal static OutboxStoreIdentity FromConnection(string provider, DbConnection connection, string schema, string table)
    {
        var source = connection.GetType().FullName == "Microsoft.Data.Sqlite.SqliteConnection"
            ? GetSqliteSource(connection) : connection.DataSource;
        return new(provider, source, connection.Database, schema, table);
    }

    private static string GetSqliteSource(DbConnection connection)
    {
        // An open SQLite connection reports an absolute filename (empty for named memory databases).
        // Read the provider's canonical settings so an active writer and an unopened store compare equally.
        var settings = DbProviderFactories.GetFactory(connection)!.CreateConnectionStringBuilder()!;
        settings.ConnectionString = connection.ConnectionString;
        var name = (string)settings["Data Source"];
        var mode = settings["Mode"].ToString();
        var cache = settings["Cache"].ToString();
        var isUri = name.StartsWith("file:", StringComparison.Ordinal);
        if (isUri && name.Contains('?'))
        {
            var query = System.Web.HttpUtility.ParseQueryString(name[(name.IndexOf('?') + 1)..]);
            mode = query["mode"] ?? mode;
            cache = query["cache"] ?? cache;
        }
        var memory = string.Equals(mode, "memory", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("file::memory:", StringComparison.Ordinal);
        if (name is "" or ":memory:" || memory && !string.Equals(cache, "shared", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A shared Outbox requires a persistent or explicitly shared named SQLite database.");
        if (memory) return "memory:" + name;
        return isUri ? name : "path:" + Path.GetFullPath(name);
    }
}

internal sealed record OutboxStorePolicy(
    TimeSpan DeliveryLease, int BatchSize, int DeliveryConcurrency, TimeSpan PollInterval,
    int CleanupBatchSize, TimeSpan CleanupInterval, TimeSpan CleanupTimeBudget, TimeSpan StatusInterval,
    TimeSpan RetryBaseDelay, TimeSpan RetryMaxDelay, TimeSpan DeliveredRetention,
    LeaseCoordinatorOptions MaintenanceLease, LeaseStoreSelection? MaintenanceLeaseStore)
{
    internal static OutboxStorePolicy From(RepositoryOutboxOptions options) => new(
        options.DeliveryLease, options.BatchSize, options.DeliveryConcurrency, options.PollInterval,
        options.CleanupBatchSize, options.CleanupInterval, options.CleanupTimeBudget, options.StatusInterval,
        options.RetryBaseDelay, options.RetryMaxDelay, options.DeliveredRetention,
        options.MaintenanceLease, options.MaintenanceLeaseStore);
}
