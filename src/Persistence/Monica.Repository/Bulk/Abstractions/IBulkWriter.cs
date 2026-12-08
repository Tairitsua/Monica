using Microsoft.EntityFrameworkCore;
using Monica.Repository.Bulk.Models;

namespace Monica.Repository.Bulk.Abstractions;

/// <summary>Creates explicit native insert operations for mapped rows in a writable managed repository transaction.</summary>
/// <remarks>Rows need not implement IEntity. This service does not load aggregates or own a context or transaction.</remarks>
public interface IBulkWriter
{
    /// <summary>Describes an insert without executing database I/O. Audit stamping is disabled by default.</summary>
    /// <remarks>
    /// Execute non-empty input only during active writable work in the supplied physical context's UnitOfWork.
    /// Empty input is a no-op after cancellation validation. Input rows remain caller-owned;
    /// do not mutate them or use the context concurrently during execution. Generated values are not hydrated.
    /// </remarks>
    BulkInsertOperation<TRow> Insert<TRow>(DbContext context, IReadOnlyCollection<TRow> rows) where TRow : class;
}
