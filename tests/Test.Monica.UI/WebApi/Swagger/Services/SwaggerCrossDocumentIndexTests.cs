using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi;
using Monica.WebApi.Swagger.Abstractions;
using Monica.WebApi.UI.UISwagger.Services;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Services;

public sealed class SwaggerCrossDocumentIndexTests
{
    [Fact]
    public async Task EnsureAllLoadedAsync_WhenOneDocumentFails_ShouldIsolateFailureAndCoalesceLoadThenRefresh()
    {
        var provider = new ControlledProvider();
        var index = new SwaggerCrossDocumentIndex(provider, new SwaggerDocumentProjector(), Substitute.For<IHostApplicationLifetime>());
        var ct = TestContext.Current.CancellationToken;
        Assert.All(index.Snapshots, entry => Assert.Equal(SwaggerDocumentStatus.Unloaded, entry.Status));
        var loading = index.EnsureAllLoadedAsync(ct);
        await provider.BothStarted.Task.WaitAsync(ct);
        Assert.All(index.Snapshots, entry => Assert.Equal(SwaggerDocumentStatus.Loading, entry.Status));
        var same = index.LoadDocumentAsync("good", cancellationToken: ct);
        provider.Release.TrySetResult();
        await Task.WhenAll(loading, same);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(SwaggerDocumentStatus.Ready, index.Snapshots.Single(item => item.Name == "good").Status);
        Assert.Equal(SwaggerDocumentStatus.Failed, index.Snapshots.Single(item => item.Name == "bad").Status);
        Assert.Contains("generation failed", index.Snapshots.Single(item => item.Name == "bad").ErrorMessage);
        await index.EnsureAllLoadedAsync(ct);
        Assert.Equal(2, provider.Calls);
        provider.Fail = false;
        await index.RefreshAllAsync(ct);
        Assert.Equal(4, provider.Calls);
        Assert.All(index.Snapshots, item => Assert.Equal(SwaggerDocumentStatus.Ready, item.Status));
    }

    [Fact]
    public async Task StartLoading_WhenPrerenderHandsOffToAnotherViewer_ShouldJoinTheSameProducerAfterCancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = new ControlledProvider();
        var index = new SwaggerCrossDocumentIndex(provider, new SwaggerDocumentProjector(), Substitute.For<IHostApplicationLifetime>());
        var initial = index.Snapshots;

        index.StartLoading("GOOD");
        var selected = index.Snapshots;
        Assert.Equal(SwaggerDocumentStatus.Loading, selected[0].Status);
        Assert.Equal(SwaggerDocumentStatus.Unloaded, selected[1].Status);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var caller = index.LoadDocumentAsync("good", cancellationToken: canceled.Token);
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller);

        index.StartLoading(null);
        await provider.BothStarted.Task.WaitAsync(ct);
        var viewer = index.LoadDocumentAsync("good", cancellationToken: ct);
        Assert.False(viewer.IsCompleted);
        provider.Release.TrySetResult();

        var ready = await viewer;
        await index.EnsureAllLoadedAsync(ct);
        Assert.Equal(2, provider.Calls);
        Assert.Same(ready, index.GetSnapshot("GOOD"));
        Assert.Equal(SwaggerDocumentStatus.Ready, ready.Status);
        Assert.Equal(SwaggerDocumentStatus.Failed, index.GetSnapshot("bad")!.Status);
        Assert.All(initial, snapshot => Assert.Equal(SwaggerDocumentStatus.Unloaded, snapshot.Status));
        Assert.Equal(SwaggerDocumentStatus.Loading, selected[0].Status);
        Assert.Equal(SwaggerDocumentStatus.Unloaded, selected[1].Status);
    }

    private sealed class ControlledProvider : ISwaggerDocumentProvider
    {
        public IReadOnlyList<string> DocumentNames { get; } = ["good", "bad"];
        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail { get; set; } = true;
        public int Calls;
        public async Task<OpenApiDocument> GetDocumentAsync(string documentName, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref Calls) >= 2) BothStarted.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            if (documentName == "bad" && Fail) throw new InvalidOperationException("generation failed");
            return new OpenApiDocument { Info = new OpenApiInfo { Title = documentName, Version = "v1" }, Paths = new OpenApiPaths() };
        }
    }
}

