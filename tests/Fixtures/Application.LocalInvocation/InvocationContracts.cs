using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;

namespace Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;

/// <summary>Coordinates a child call with an explicit transaction relationship.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "transactions/Coordinate")]
public sealed record CommandCoordinate(bool Independent = false, bool FailParent = false, bool FailChild = false,
    bool CallOriginalAfterView = false) : ICommand<TransactionReceipt>;

/// <summary>Writes in the selected participant and calls a nested query.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "transactions/Child")]
public sealed record CommandTransactionChild(bool Fail = false) : ICommand<TransactionReceipt>;

/// <summary>Reads the receiving operation's scope identity.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "transactions/Scope")]
public sealed record QueryTransactionScope(bool Cancel = false) : IQuery<Guid>;

/// <summary>Reads transactional state or returns a deliberately selected query outcome.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "transactions/Read")]
public sealed record QueryReadTransaction(global::Monica.Core.Results.ResultStatus? Rejection = null,
    QueryFault Fault = QueryFault.None) : IQuery<QueryTransactionReceipt>;

/// <summary>Probes query semantics with GET binding.</summary>
[HttpEndpoint(ApiHttpMethod.Get, "probe-get")]
public sealed record QueryGet : IQuery<string>;

/// <summary>Probes query semantics with POST binding.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "probe")]
public sealed record QueryPost : IQuery<string>;

/// <summary>Probes command semantics with GET binding.</summary>
[HttpEndpoint(ApiHttpMethod.Get, "probe")]
public sealed record CommandGet : ICommand<string>;

/// <summary>Probes an explicit query transaction override.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "probe-override")]
public sealed record QueryOverride : IQuery<string>;

/// <summary>Reads through an explicitly selected consistency transaction.</summary>
[HttpEndpoint(ApiHttpMethod.Post, "transactions/ConsistentRead")]
public sealed record QueryConsistentRead(ConsistencyAction Action = ConsistencyAction.Read) : IQuery<QueryTransactionReceipt>;

public enum QueryFault { None, Exception, Cancellation, CaughtSql }
public enum ConsistencyAction
{
    Read, Save, SaveAsync, Flush, DomainEvent, Publish, BulkPublish, LocalPublish, NativeWrite,
    BulkInsert, SharedCommand, IndependentCommand, OrdinaryEvents
}
public sealed record QueryTransactionReceipt(bool HasTransaction, int Rows);

public sealed record TransactionReceipt(Guid ScopeId, Guid ChildScopeId, Guid GrandchildScopeId, string? User);
