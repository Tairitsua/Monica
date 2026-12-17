using Monica.ApplicationModel.ModelQuery.Abstractions;

namespace Monica.ApplicationModel.ModelQuery.Models;

/// <summary>
/// Request DTO for bulk deletion.
/// </summary>
public class CrudBulkDeleteRequestDto<TKey> : IHasRequestIds<TKey>
{
    public List<TKey> Ids { get; set; } = [];
}
