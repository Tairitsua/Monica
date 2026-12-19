using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.Core.Results;
using Monica.ModelQuery.Abstractions;
using Monica.ModelQuery.Models;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Queries.Services;

namespace Monica.Repository.Queries.Abstractions;

/// <summary>A scoped, deferred definition for reading typed resource rows.</summary>
/// <remarks>
/// Create with <c>IResourceQueryExecutor&lt;TEntity&gt;.From</c>. Each operation executes independently.
/// Keep captured filter inputs stable and finish enumeration before reusing the same database context.
/// </remarks>
public sealed class ResourceQuery<TEntity, TRow>
    where TEntity : class, IEntity
    where TRow : class
{
    private readonly ResourceQueryExecutor<TEntity> _executor;
    private readonly Func<CancellationToken, Task<IQueryable<TEntity>>> _createQuery;
    private readonly Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TRow>> _readRows;
    private readonly ResourceQueryOptions<TEntity> _options;
    private readonly IFieldSelectionRequest? _fields;

    internal ResourceQuery(ResourceQueryExecutor<TEntity> executor, Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TRow>> readRows,
        ResourceQueryOptions<TEntity> options, IFieldSelectionRequest? fields)
    {
        _executor = executor;
        _createQuery = createQuery;
        _readRows = readRows;
        _options = options;
        _fields = fields;
    }

    /// <summary>Resolves the same offset, limit and page metadata for custom multi-source materialization.</summary>
    public ResourcePageWindow GetPageWindow() => _options.GetPageWindow();

    /// <summary>Reads full rows with the matching entity count. An <c>IEntityDto&lt;TKey&gt;</c> row supplies the cursor.</summary>
    public Task<Page<TRow>> PageAsync(CancellationToken cancellationToken = default)
        => _executor.ReadPageAsync(_createQuery, _options, _readRows, cancellationToken);

    /// <summary>Streams full rows up to the limit, without counting, deduplicating or applying an offset.</summary>
    public IAsyncEnumerable<TRow> StreamAsync(CancellationToken cancellationToken = default)
        => _executor.ReadStreamAsync(_createQuery, _options, _readRows, false, cancellationToken);

    /// <summary>
    /// Enables entity field selection for this read. Validates fields immediately, before opening the source.
    /// A selection bypasses the full-row reader. Only enable this for endpoints exposing the model's query fields.
    /// </summary>
    public RequestedFields WithRequestedFields()
        => new(this, _fields?.GetFieldSelection() is { } selection ? _executor.CreateProjection(selection) : null);

    /// <summary>Reads the prepared entity fields, falling back to the original typed rows when no fields were requested.</summary>
    public readonly struct RequestedFields
    {
        private readonly ResourceQuery<TEntity, TRow> _query;
        private readonly FieldProjection<TEntity>? _projection;

        internal RequestedFields(ResourceQuery<TEntity, TRow> query, FieldProjection<TEntity>? projection)
        {
            _query = query;
            _projection = projection;
        }

        /// <summary>Whether the request selects entity fields and bypasses the full-row reader.</summary>
        public bool HasSelection => _projection is not null;

        /// <summary>Counts and pages the selected tuples or full rows. Only full rows carry navigation metadata.</summary>
        public Task<Page<object>> PageAsync(CancellationToken cancellationToken = default)
            => _projection is null
                ? _query._executor.ReadPageAsync<object>(_query._createQuery, _query._options, _query._readRows, cancellationToken)
                : _query._executor.ReadSelectedPageAsync(_query._createQuery, _query._options, _projection, cancellationToken);

        /// <summary>Streams selected fields or full rows with the same limit and ordering as a typed stream.</summary>
        public IAsyncEnumerable<object> StreamAsync(CancellationToken cancellationToken = default)
        {
            if (_projection is not { } projection) return _query.StreamAsync(cancellationToken);
            return _query._executor.ReadStreamAsync(_query._createQuery, _query._options,
                (source, _) => (IAsyncEnumerable<object>)projection.Apply(source), true, cancellationToken);
        }
    }
}
