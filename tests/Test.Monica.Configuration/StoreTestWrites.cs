using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;

namespace Test.Monica.Configuration;

internal static class StoreTestWrites
{
    internal static async Task<ConfigurationEffectiveValueDocument> CommitValueAsync(this IConfigurationStore store,
        ConfigurationEffectiveValueSaveRequest write, CancellationToken ct)
    {
        var key = write.Definition.DefinitionKey;
        var saved = await store.CommitAsync(new()
        {
            MutationGroup = new()
            {
                GroupId = Guid.NewGuid().ToString("D"), Label = "Fixture setup", DefinitionKeys = [key],
                MutationCount = 1, CreatedTime = DateTimeOffset.UtcNow
            },
            Items = [new() { SaveRequest = write, Histories = [] }]
        }, ct);
        return saved.Documents[key]!;
    }
}
