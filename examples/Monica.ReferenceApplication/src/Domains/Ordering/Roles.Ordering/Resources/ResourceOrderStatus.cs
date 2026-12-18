using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering.Models;

namespace Roles.Ordering.Resources;

/// <summary>Serves the small order status dictionary for HTTP clients.</summary>
internal sealed class ResourceOrderStatus : ResourceService
{
    /// <summary>Lists all order status names.</summary>
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "api/v1/Ordering/statuses")]
    public Task<Result<string[]>> ListAsync() => Task.FromResult(Result.Success(Enum.GetNames<OrderStatus>()));
}
