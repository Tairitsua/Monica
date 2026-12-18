using Monica.Application.Abstractions;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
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

    private readonly OperationCatalog _catalog = OperationCatalog.FromAssemblies([typeof(EndpointTransportProbeManifest).Assembly]);

    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [new(nameof(DomainId.Ordering), typeof(DomainDeclaration).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [new(RoleId, nameof(DomainId.Ordering), typeof(ResourceEndpointTransportProbe).Assembly.GetName().Name!)];

    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        _catalog.Operations
            .Where(operation => operation.Binding?.ImplementationType == typeof(ResourceEndpointTransportProbe) ||
                                operation.Binding?.ImplementationType == typeof(QueryHandlerQueryRemote))
            .ToArray();

    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients =>
        _catalog.ApiClients.Where(client => client.InterfaceType == typeof(IInvocationQueryApi)).ToArray();
}

[Tags("Endpoint transport")]
internal sealed class QueryHandlerQueryRemote(EndpointProbeState state) : QueryHandler<IInvocationQueryApi>
{
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/remote/{region}")]
    public Task<Result<EndpointRemoteQueryObservation>> QueryRemoteAsync(string region, EndpointRemoteQuery input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        state.RecordOperation();
        return Task.FromResult(Result.Success(new EndpointRemoteQueryObservation(region, input,
            input.Priority, input.LocalNote)));
    }
}

/// <summary>Exercises documented endpoint transport behavior.</summary>
[Tags("Endpoint transport")]
internal sealed class ResourceEndpointTransportProbe(EndpointProbeState state, EndpointProbeScope scope)
    : ResourceService
{
    /// <inheritdoc cref="EndpointProbeDocumentation"/>
    /// <param name="tenant">The tenant in the route.</param>
    /// <param name="input">The requested filters.</param>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/query/{tenant}")]
    public Task<Result<QueryProbeResponse>> QueryAsync(int tenant, EndpointQueryProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(new QueryProbeResponse(
            tenant, input.Optional, input.When, input.Tags, input.Tenant, input.Filter)));
    }

    /// <inheritdoc cref="EndpointProbeDocumentation"/>
    /// <summary>Uses a local operation summary.</summary>
    /// <remarks>Uses local operation remarks.</remarks>
    /// <param name="tenant">The tenant in the route.</param>
    /// <param name="input">The request body.</param>
    /// <param name="key">The key in the route.</param>
    /// <response code="400">The local operation rejected the request.</response>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Put, "endpoint-probe/body/{tenant}/{key}")]
    public Task<Result<string>> BodyAsync(int tenant, EndpointBodyProbe input, string key)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success($"{tenant}:{key}:{input.Tenant}:{input.Key}"));
    }

    /// <summary><inheritdoc cref="EndpointProbeDocumentation"/></summary>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/converted")]
    public Task<Result<string>> ConvertedAsync(EndpointConvertibleBodyProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(input.Label));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/uri")]
    public Task<Result<string>> UriAsync(Uri input) =>
        Task.FromResult(Result.Success(input.OriginalString));

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/duration")]
    public Task<Result<TimeSpan>> DurationAsync(TimeSpan input) =>
        Task.FromResult(Result.Success(input));

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/search", Binding = ApiRequestBinding.Query)]
    public Task<Result<EndpointScalarProbe>> SearchAsync(string term, int? limit = 5,
        EndpointProbeMode mode = EndpointProbeMode.Current)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(new EndpointScalarProbe(term, limit, mode)));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/optional/{id:int?}")]
    public Task<Result<int?>> OptionalRouteAsync(int? id = 42) =>
        Task.FromResult(Result.Success(id));

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/catch/{**path}")]
    public Task<Result<string?>> CatchRouteAsync(string? path = null) =>
        Task.FromResult(Result.Success<string?>(path));

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/time")]
    public Task<Result<EndpointTimeProbe>> TimeAsync(DateTime when, DateTimeOffset offset)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success(new EndpointTimeProbe(
            when.Ticks, when.Kind, offset.Offset, offset.UtcDateTime.Ticks)));
    }

    /// <inheritdoc cref="EndpointProbeScope"/>
    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/form/{id}", Binding = ApiRequestBinding.Form)]
    public Task<Result<string>> FormAsync(int id, EndpointFormProbe input)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success($"{id}:{input.Id}:{input.Label}:{input.File!.FileName}:{input.File.Length}"));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/collection")]
    [CollectionResponse(typeof(QueryProbeResponse))]
    public Task<Result<IReadOnlyList<object>>> CollectionAsync(int[] ids)
    {
        state.RecordOperation();
        return Task.FromResult(Result.Success<IReadOnlyList<object>>(
            ids.Select(id => (object)new QueryProbeResponse(id, null, null, [])).ToArray()));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/download")]
    public Task<Result<FileDownload>> DownloadAsync(bool fail = false)
    {
        state.RecordOperation();
        return Task.FromResult(fail
            ? Result.Failure<FileDownload>("The export is unavailable.", ResultStatus.NotFound)
            : Result.Success(FileDownload.FromStream(new DownloadProbeStream(state), "text/plain", "probe.txt")));
    }

    [QueryOperation]
    [PublicHttp(ApiHttpMethod.Post, "endpoint-probe/stream")]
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
    [PublicHttp(ApiHttpMethod.Get, "endpoint-probe/authorized")]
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
    /// <summary>The tenant in the query.</summary>
    public int? Tenant { get; init; }
    public int? Optional { get; init; }
    [JsonPropertyName("observedAt")]
    public DateTime? When { get; init; }

    /// <summary>The tags used to select endpoint values.</summary>
    public string[] Tags { get; init; } = [];
    public EndpointQueryFilter? Filter { get; init; }
}

public sealed record EndpointQueryFilter(string Code);

public sealed class EndpointRemoteQuery
{
    public string? Region { get; init; }
    [JsonPropertyName("observedAt")]
    public DateTime When { get; init; }
    public DateTimeOffset Instant { get; init; }
    public EndpointProbeMode Mode { get; init; }
    public Uri? Source { get; init; }
    public TimeSpan? Window { get; init; }
    public Version[] Versions { get; init; } = [];
    public string[] Tags { get; init; } = [];
    public EndpointQueryFilter? Filter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Priority { get; init; } = 42;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public string LocalNote { get; init; } = "receiver default";
}

public sealed record EndpointRemoteQueryObservation(string RouteRegion, EndpointRemoteQuery Query,
    int ReceivedPriority, string ReceivedLocalNote);

public sealed record QueryProbeResponse(int Tenant, int? Optional, DateTime? When, string[] Tags,
    int? QueryTenant = null, EndpointQueryFilter? Filter = null);

public sealed class EndpointBodyProbe
{
    public int Tenant { get; init; }

    [JsonPropertyName("wire-key")]
    public required string Key { get; init; }
}

[TypeConverter(typeof(EndpointConvertibleBodyProbeConverter))]
public sealed record EndpointConvertibleBodyProbe(string Label);

public sealed class EndpointConvertibleBodyProbeConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) =>
        value is string text ? new EndpointConvertibleBodyProbe(text) : base.ConvertFrom(context, culture, value);
}

public enum EndpointProbeMode
{
    Current,
    History
}

public sealed record EndpointScalarProbe(string Term, int? Limit, EndpointProbeMode Mode);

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
