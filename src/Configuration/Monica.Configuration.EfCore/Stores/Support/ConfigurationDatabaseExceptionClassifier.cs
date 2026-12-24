using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Monica.Configuration.EfCore.Stores.Support;

internal static class ConfigurationDatabaseExceptionClassifier
{
    internal static bool IsMissingSchemaObject(Exception exception)
    {
        return ContainsDatabaseException(exception, static databaseException =>
            GetStringProperty(databaseException, "SqlState") is "42P01"
            || GetStringProperty(databaseException, "SqlState") is "42703"
            || GetIntProperty(databaseException, "Number") is 208 or 1146
            || GetIntProperty(databaseException, "Number") is 207 or 1054
            || GetIntProperty(databaseException, "SqliteErrorCode") is 1
               && (databaseException.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
                   || databaseException.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool CanRetryTransaction(Exception exception) =>
        ContainsDatabaseException(exception, static db =>
            GetStringProperty(db, "SqlState") is "40001" or "40P01"
            || GetIntProperty(db, "Number") == 1205
            || GetIntProperty(db, "SqliteErrorCode") is 5 or 6);

    internal static bool IsWriteConflict(Exception exception) =>
        exception is DbUpdateConcurrencyException || ContainsDatabaseException(exception, static databaseException =>
            GetStringProperty(databaseException, "SqlState") == "23505"
            || GetIntProperty(databaseException, "Number") is 2601 or 2627 or 1062
            || GetIntProperty(databaseException, "SqliteExtendedErrorCode") is 1555 or 2067);

    private static bool ContainsDatabaseException(
        Exception exception,
        Func<DbException, bool> predicate)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException databaseException && predicate(databaseException))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetStringProperty(object instance, string propertyName)
    {
        return instance.GetType().GetProperty(propertyName)?.GetValue(instance) as string;
    }

    private static int? GetIntProperty(object instance, string propertyName)
    {
        return instance.GetType().GetProperty(propertyName)?.GetValue(instance) as int?;
    }
}
