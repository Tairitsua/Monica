using Domains.Ordering.Configurations;
using Domains.Ordering.Repositories;
using Microsoft.Extensions.Options;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Models;
using Roles.Ordering.Mappers;

namespace Roles.Ordering.Queries;

/// <summary>Get orders.</summary>
[BuildingBlockMetadata("Get orders")]
internal sealed class QueryHandlerGetOrders(IRepositoryOrder repository, IOptions<OptionsOrdering> options) : QueryHandler<IOrderingQueryApi>
{
    /// <inheritdoc cref="IOrderingQueryApi.GetOrdersAsync"/>
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/queries/GetOrders")]
    public async Task<Result<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        IReadOnlyList<OrderDto> response = orders
            .Take(options.Value.MaximumOrdersReturned)
            .Select(MapperOrder.ToDto)
            .ToArray();
        return Result.Success<IReadOnlyList<OrderDto>>(response);
    }
}
