using Microsoft.JSInterop;

namespace Test.Monica.UI;

/// <summary>Supplies one explicitly controlled JS module while preserving bUnit's other interop behavior.</summary>
internal sealed class TestJsModuleRuntime(IJSRuntime fallback, string importPath, IJSObjectReference module) : IJSRuntime
{
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
        identifier == "import" && args is [string path] && path == importPath
            ? ValueTask.FromResult((TValue)(object)module)
            : fallback.InvokeAsync<TValue>(identifier, cancellationToken, args);
}
