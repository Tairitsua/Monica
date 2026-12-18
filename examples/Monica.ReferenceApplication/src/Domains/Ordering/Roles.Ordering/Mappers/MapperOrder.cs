using Domains.Ordering.Entities;
using Platform.Protocol.Domains.Ordering.Models;

namespace Roles.Ordering.Mappers;

internal static class MapperOrder
{
    public static OrderDto ToDto(Order order)
    {
        var snapshot = order.CaptureSnapshot();
        return new OrderDto(
            snapshot.Id,
            snapshot.OrderNumber,
            snapshot.CustomerName,
            snapshot.Total,
            snapshot.Status,
            snapshot.CreatedAtUtc,
            snapshot.ApprovedAtUtc);
    }
}
