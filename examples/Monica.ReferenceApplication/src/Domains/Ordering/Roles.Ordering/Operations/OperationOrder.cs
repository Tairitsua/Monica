using Domains.Ordering.Configurations;
using Domains.Ordering.Entities;
using Domains.Ordering.Interfaces;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Events;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Models;
using Roles.Ordering.Utilities;

namespace Roles.Ordering.Operations;

/// <summary>Implements order management for the owning role.</summary>
[BuildingBlockMetadata("Order management")]
internal sealed class OperationOrder(IRepositoryOrder repository, ILocalEventBus localEventBus, IOptions<OptionsOrdering> options) : IContractOrder
{
    /// <inheritdoc />
    public async Task<Result<OrderDto>> CreateOrderAsync(
        InputCreateOrder request,
        CancellationToken cancellationToken)
    {
        try
        {
            var order = Order.Create(request.OrderNumber, request.CustomerName, request.Total);
            await repository.AddAsync(order, cancellationToken);
            return Result.Success(UtilsOrderMapping.ToDto(order));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Result.Failure<OrderDto>(exception.Message);
        }
    }

    /// <inheritdoc />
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

            return Result.Success(UtilsOrderMapping.ToDto(order));
        }
        catch (InvalidOperationException exception)
        {
            return Result.Failure<OrderDto>(exception.Message);
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        CancellationToken cancellationToken)
    {
        var orders = await repository.ListAsync(cancellationToken);
        IReadOnlyList<OrderDto> response = orders
            .Take(options.Value.MaximumOrdersReturned)
            .Select(UtilsOrderMapping.ToDto)
            .ToArray();
        return Result.Success<IReadOnlyList<OrderDto>>(response);
    }
}
