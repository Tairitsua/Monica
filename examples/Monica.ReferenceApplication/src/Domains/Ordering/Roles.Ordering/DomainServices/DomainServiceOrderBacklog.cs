using Domains.Ordering.Configurations;
using Microsoft.Extensions.Options;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;

namespace Roles.Ordering.DomainServices;

/// <summary>Checks the ordering role's warning threshold against the reporting owner's snapshot.</summary>
[BuildingBlockMetadata("Check order backlog threshold")]
public sealed class DomainServiceOrderBacklog(IOrderingQueryApi queries, IOptions<OptionsOrdering> options) : DomainService
{
    /// <summary>Returns whether the current reporting backlog calls for attention.</summary>
    public async Task<Result<bool>> NeedsAttentionAsync(CancellationToken cancellationToken)
    {
        var backlog = await queries.GetOrderBacklogAsync(cancellationToken);
        return backlog.IsSuccess()
            ? Result.Success(backlog.Data!.DraftOrders >= options.Value.BacklogWarningThreshold)
            : Result.Failure<bool>(backlog.Message ?? string.Empty, backlog.Status);
    }
}
