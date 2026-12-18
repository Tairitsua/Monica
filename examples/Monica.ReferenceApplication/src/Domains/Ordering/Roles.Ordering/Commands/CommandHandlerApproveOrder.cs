using Domains.Ordering.Repositories;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Events;
using Platform.Protocol.Domains.Ordering.Models;
using Roles.Ordering.Mappers;

namespace Roles.Ordering.Commands;

/// <summary>Approve order.</summary>
[BuildingBlockMetadata("Approve order")]
internal sealed class CommandHandlerApproveOrder(IRepositoryOrder repository, ILocalEventBus localEventBus) : CommandHandler<IOrderingCommandApi>
{
    /// <inheritdoc cref="IOrderingCommandApi.ApproveOrderAsync"/>
    [PublicHttp(ApiHttpMethod.Post, "api/v1/Ordering/commands/ApproveOrder")]
    public async Task<Result<OrderDto>> ApproveOrderAsync(
        InputApproveOrder request,
        CancellationToken cancellationToken)
    {
        var order = await repository.FindAsync(request.OrderId, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderDto>($"Order '{request.OrderId}' was not found.");
        }

        try
        {
            var approvedAtUtc = DateTimeOffset.UtcNow;
            order.Approve(approvedAtUtc);
            await repository.SaveAsync(order, cancellationToken);

            var approvalEvent = new EventOrderApproved
            {
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                ApprovedAtUtc = approvedAtUtc
            };

            // This sample uses a process-local dictionary. Durable applications enqueue an outbox message
            // in the same relational context as the order instead of publishing directly.
            await localEventBus.PublishAsync(approvalEvent, cancellationToken: cancellationToken);

            return Result.Success(MapperOrder.ToDto(order));
        }
        catch (InvalidOperationException exception)
        {
            return Result.Failure<OrderDto>(exception.Message);
        }
    }
}
