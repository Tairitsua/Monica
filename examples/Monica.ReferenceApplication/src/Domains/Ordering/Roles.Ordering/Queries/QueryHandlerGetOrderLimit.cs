using Domains.Ordering.Configurations;
using Microsoft.Extensions.Options;
using Monica.Application.Abstractions;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;

namespace Roles.Ordering.Queries;

/// <summary>Returns the collection limit for colocated callers.</summary>
internal sealed class QueryHandlerGetOrderLimit(IOptions<OptionsOrdering> options) : QueryHandler<IOrderingQueryApi>
{
    /// <inheritdoc cref="IOrderingQueryApi.GetOrderLimitAsync"/>
    public Task<Result<int>> GetOrderLimitAsync(CancellationToken cancellationToken)
        => Task.FromResult(Result.Success(options.Value.MaximumOrdersReturned));
}
