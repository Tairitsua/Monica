using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using global::ApplicationModel.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Monica.Application;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.Results;

namespace ApplicationInvocation.Fixtures;

public sealed class EndpointTransportProbeManifest : IApplicationManifest
{
    public const string RoleId = "ordering.invocation";

    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [new(nameof(DomainId.Ordering), typeof(DomainDeclaration).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [new(RoleId, nameof(DomainId.Ordering), typeof(OperationEndpointTransportProbe).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        OperationCatalog.FromAssemblies([typeof(OperationEndpointTransportProbe).Assembly]).Operations
            .Where(operation => operation.Binding?.ImplementationType == typeof(OperationEndpointTransportProbe))
            .ToArray();

    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
}

/// <summary>Exercises documented endpoint transport behavior.</summary>
[OperationGroup("endpoint-probe", Tags = ["Endpoint transport"])]
internal sealed class OperationEndpointTransportProbe(EndpointProbeState state, EndpointProbeScope scope)
{
    /// <inheritdoc cref="EndpointProbeDocumentation"/>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "query/{tenant}")]
    [PublicHttp(ApiHttpMethod.Post, "query/{tenant}", Canonical = true)]
    public Task<Result<QueryProbeResponse>> QueryAsync(int tenant, EndpointQueryProbe input, int? optional = null)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(new QueryProbeResponse(tenant, optional, input.When, input.Tags)));
    }

    /// <inheritdoc cref="EndpointProbeDocumentation"/>
    /// <summary>Uses a local operation summary.</summary>
    /// <remarks>Uses local operation remarks.</remarks>
    /// <param name="tenant">The tenant in the route.</param>
    /// <param name="input">The request body.</param>
    /// <response code="400">The local operation rejected the request.</response>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Put, "body/{tenant}/{key}")]
    public Task<Result<string>> BodyAsync(int tenant, EndpointBodyProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success($"{tenant}:{input.Tenant}:{input.Key}"));
    }

    /// <summary><inheritdoc cref="EndpointProbeDocumentation"/></summary>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "composite/{id}")]
    [PublicHttp(ApiHttpMethod.Post, "composite/{id}", Canonical = true)]
    [PublicHttp(ApiHttpMethod.Post, "composite-form/{id}", Binding = ApiRequestBinding.Form)]
    public Task<Result<EndpointCompositeProbe>> CompositeAsync(EndpointCompositeProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(input));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "time")]
    public Task<Result<EndpointTimeProbe>> TimeAsync(DateTime when, DateTimeOffset offset)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(new EndpointTimeProbe(
            when.Ticks, when.Kind, offset.Offset, offset.UtcDateTime.Ticks)));
    }

    /// <inheritdoc cref="EndpointProbeScope"/>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "form", Binding = ApiRequestBinding.Form)]
    [PublicHttp(ApiHttpMethod.Post, "form/{id}", Binding = ApiRequestBinding.Form)]
    public Task<Result<string>> FormAsync(EndpointFormProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success($"{input.Id}:{input.Label}:{input.File!.FileName}:{input.File.Length}"));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "collection")]
    [CollectionResponse(typeof(QueryProbeResponse))]
    public Task<Result<IReadOnlyList<object>>> CollectionAsync(int[] ids)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success<IReadOnlyList<object>>(
            ids.Select(id => (object)new QueryProbeResponse(id, null, null, [])).ToArray()));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "download")]
    public Task<Result<FileDownload>> DownloadAsync(bool fail = false)
    {
        state.RecordOperation();
        return Task.FromResult(fail
            ? Result.Failure<FileDownload>("The export is unavailable.", ResultStatus.NotFound)
            : Result.Success(FileDownload.FromStream(new DownloadProbeStream(state), "text/plain", "probe.txt")));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "stream")]
    public async IAsyncEnumerable<int> StreamAsync(EndpointStreamProbe input,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        state.RecordOperation();
        for (var index = 0; index < input.Count; index++)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            scope.EnsureActive();
            yield return index;
        }
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "authorized")]
    [Authorize(Policy = "probe-once")]
    public Task<Result> AuthorizedAsync()
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success());
    }

    private sealed class DownloadProbeStream(EndpointProbeState state) : MemoryStream("probe"u8.ToArray(), writable: false)
    {
        private int _disposed;

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0) state.RecordDownloadDisposed();
            base.Dispose(disposing);
        }
    }
}

/// <summary>The selected endpoint inputs.</summary>
public sealed class EndpointQueryProbe
{
    public DateTime? When { get; init; }

    /// <summary>The tags used to select endpoint values.</summary>
    public string[] Tags { get; init; } = [];
}

public sealed record QueryProbeResponse(int Tenant, int? Optional, DateTime? When, string[] Tags);

public sealed class EndpointBodyProbe
{
    public int Tenant { get; init; }

    [JsonPropertyName("wire-key")]
    public required string Key { get; init; }
}

public sealed record EndpointCompositeProbe([property: Range(1, int.MaxValue)] int Id, string Label);

public sealed record EndpointTimeProbe(long Ticks, DateTimeKind Kind, TimeSpan Offset, long UtcTicks);

public sealed class EndpointFormProbe
{
    public int Id { get; init; }

    public string? Label { get; init; }
    [Required]
    public IFormFile? File { get; init; }
}

public sealed record EndpointStreamProbe([property: Range(1, 100)] int Count);

public sealed class EndpointProbeScope : IDisposable
{
    private bool _disposed;

    public void EnsureActive() => ObjectDisposedException.ThrowIf(_disposed, this);
    public void Dispose() => _disposed = true;
}

public sealed class EndpointProbeState
{
    private int _operations;
    private int _middlewareReads;
    private int _downloadsDisposed;
    private int _authorizationChecks;

    public int Operations => Volatile.Read(ref _operations);
    public int MiddlewareReads => Volatile.Read(ref _middlewareReads);
    public int DownloadsDisposed => Volatile.Read(ref _downloadsDisposed);
    public int AuthorizationChecks => Volatile.Read(ref _authorizationChecks);

    public void RecordOperation() => Interlocked.Increment(ref _operations);
    public void RecordMiddlewareRead() => Interlocked.Increment(ref _middlewareReads);
    public void RecordDownloadDisposed() => Interlocked.Increment(ref _downloadsDisposed);
    public bool AuthorizeOnce() => Interlocked.Increment(ref _authorizationChecks) == 1;
}
