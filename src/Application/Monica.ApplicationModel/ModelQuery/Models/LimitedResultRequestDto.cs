using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.ModelQuery.Abstractions;

namespace Monica.ApplicationModel.ModelQuery.Models;

/// <summary>
/// Simply implements <see cref="IHasRequestLimitedResult" />.
/// </summary>
[Serializable]
public class LimitedResultRequestDto : IHasRequestLimitedResult, IValidatableObject
{
    private int? _maxResultCount;

    /// <summary>
    /// Maximum result count should be returned.
    /// This is generally used to limit result count on paging. When omitted from an HTTP request,
    /// the query executor applies the host's configured default.
    /// </summary>
    [Range(1, 2147483647)]
    public virtual int MaxResultCount
    {
        get => _maxResultCount ?? ModelQueryPaginationDefaults.DefaultResultCount;
        set => _maxResultCount = value;
    }

    /// <inheritdoc />
    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var pagination = (validationContext.GetService(typeof(IOptions<ModelQueryPaginationOptions>)) as
            IOptions<ModelQueryPaginationOptions>)?.Value ?? new ModelQueryPaginationOptions();

        var maximumResultCount = GetMaximumResultCount(pagination);
        if ((_maxResultCount ?? pagination.DefaultResultCount) > maximumResultCount)
        {
            yield return new ValidationResult(
                $"{nameof(MaxResultCount)} exceeds the limit of {maximumResultCount}.",
                [nameof(MaxResultCount)]);
        }
    }

    /// <summary>
    /// Resolves the host-specific maximum for this request type.
    /// </summary>
    /// <param name="pagination">The current host's pagination options.</param>
    /// <returns>The largest accepted result count.</returns>
    protected virtual int GetMaximumResultCount(ModelQueryPaginationOptions pagination)
    {
        return pagination.MaximumResultCount;
    }

    /// <summary>Applies the host's default page size only when the caller has not supplied a limit.</summary>
    /// <remarks>Call before deriving the query window. Repeated calls preserve the first limit.</remarks>
    public void ApplyDefaults(ModelQueryPaginationOptions pagination)
    {
        _maxResultCount ??= pagination.DefaultResultCount;
    }
}
