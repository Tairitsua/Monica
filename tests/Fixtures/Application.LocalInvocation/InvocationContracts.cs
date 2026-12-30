namespace Test.Monica.Application.Domains.Testing.Requests;

/// <summary>Coordinates a child call with an explicit transaction relationship.</summary>
public sealed record CommandCoordinate(bool Independent = false, bool FailParent = false, bool FailChild = false,
    bool CallOriginalAfterView = false);

/// <summary>Writes in the selected participant and calls a nested query.</summary>
public sealed record CommandTransactionChild(bool Fail = false, bool InvalidResult = false);

/// <summary>Reads the receiving operation's scope identity.</summary>
public sealed record QueryTransactionScope(bool Cancel = false);

/// <summary>Reads transactional state or returns a deliberately selected query outcome.</summary>
public sealed record QueryReadTransaction(global::Monica.Core.Results.ResultStatus? Rejection = null,
    QueryFault Fault = QueryFault.None);

/// <summary>Probes query semantics with GET binding.</summary>
public sealed record QueryGet;

/// <summary>Probes query semantics with POST binding.</summary>
public sealed record QueryPost;

/// <summary>Probes command semantics with GET binding.</summary>
public sealed record CommandGet;

/// <summary>Probes an explicit query transaction override.</summary>
public sealed record QueryOverride;

/// <summary>Reads through an explicitly selected consistency transaction.</summary>
public sealed record QueryConsistentRead(ConsistencyAction Action = ConsistencyAction.Read);

public enum QueryFault { None, Exception, Cancellation, CaughtSql }
public enum ConsistencyAction
{
    Read, Save, SaveAsync, Flush, DomainEvent, Publish, BulkPublish, LocalPublish, NativeWrite,
    BulkInsert, SharedCommand, IndependentCommand, OrdinaryEvents
}
public sealed record QueryTransactionReceipt(bool HasTransaction, int Rows);

public sealed record TransactionReceipt(Guid ScopeId, Guid ChildScopeId, Guid GrandchildScopeId, string? User);
