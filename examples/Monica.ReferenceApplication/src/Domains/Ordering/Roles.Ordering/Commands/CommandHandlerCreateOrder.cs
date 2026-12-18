using Domains.Ordering.Entities;
using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Models;
using Roles.Ordering.Mappers;

namespace Roles.Ordering.Commands;

/// <summary>Create order.</summary>
[BuildingBlockMetadata("Create order")]
internal sealed class CommandHandlerCreateOrder(IRepositoryOrder repository) : CommandHandler<IOrderingCommandApi>
{
    /// <inheritdoc cref="IOrderingCommandApi.CreateOrderAsync"/>
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/commands/CreateOrder")]
    public async Task<Result<OrderDto>> CreateOrderAsync(
        InputCreateOrder request,
        CancellationToken cancellationToken)
    {
        try
        {
            var order = Order.Create(request.OrderNumber, request.CustomerName, request.Total);
            await repository.AddAsync(order, cancellationToken);
            return Result.Success(MapperOrder.ToDto(order));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Result.Failure<OrderDto>(exception.Message);
        }
    }
}
