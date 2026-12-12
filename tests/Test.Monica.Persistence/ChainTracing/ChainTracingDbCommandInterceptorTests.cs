using System.Collections;
using System.Data;
using System.Data.Common;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.JsonSerialization.Services;
using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Extensions;
using Monica.ChainTracing.Models;
using Monica.Repository.ChainTracing.Providers.EntityFrameworkCore;
using Monica.ChainTracing.Services;
using Monica.ChainTracing.Services.Support;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Repository.ChainTracing;

/// <summary>
/// Verifies command-shape aggregation: batch writers repeating the same command inside one scope
/// collapse onto a single node with a repeat count, while different shapes keep separate nodes.
/// </summary>
public sealed class ChainTracingDbCommandInterceptorTests
{
    private static readonly Guid ConnectionId = Guid.NewGuid();

    [Fact]
    public void Executing_WithoutAnActiveScope_ShouldLeaveCommandTextUnread()
    {
        var interceptor = CreateInterceptor(CreateTracing());
        using var command = CreateCommand("SELECT 1");

        Executing(interceptor, command);
        Executed(interceptor, command);

        Assert.Equal(0, command.TextReads);
    }

    [Fact]
    public void RepeatedCommands_WithSameShapeInSameScope_ShouldAggregateOntoOneNode()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);

        using var parent = tracing.BeginScope("Save batch", "Handler");
        for (var i = 0; i < 50; i++)
        {
            using var command = CreateCommand("INSERT INTO Flight (TailNo, Dep, Arr) VALUES (@p0, @p1, @p2)");
            Executing(interceptor, command);
            Executed(interceptor, command);
        }

        DatabaseChildrenOf(tracing).Should().ContainSingle()
            .Which.RepeatCount.Should().Be(49, "49 later batches aggregate onto the first node");
        var details = DatabaseChildrenOf(tracing).Single().Database!;
        details.ExecutionCount.Should().Be(50);
        details.PendingCount.Should().Be(0);
        details.TotalDurationMs.Should().Be(250);
        details.MaxDurationMs.Should().Be(5);
        details.WindowDurationMs.Should().Be(DatabaseChildrenOf(tracing).Single().DurationMs);
        details.CommandId.Should().BeNull("a group no longer identifies one command");
        var restored = JsonSerializer.Deserialize<ChainTraceNode>(JsonSerializer.Serialize(DatabaseChildrenOf(tracing).Single()))!;
        restored.Database!.TotalDurationMs.Should().Be(250);
        restored.Database.ExecutionCount.Should().Be(50);
        restored.DurationMs.Should().Be(DatabaseChildrenOf(tracing).Single().DurationMs);
    }

    [Fact]
    public void RepeatedCommands_InDifferentScopes_ShouldKeepSeparateNodes()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Parent", "Handler");

        using (var firstScope = tracing.BeginScope("First handler", "A"))
        {
            using var command = CreateCommand("SELECT * FROM Flight WHERE Id = @p0");
            Executing(interceptor, command);
            Executed(interceptor, command);
            firstScope.EndWithSuccess();
        }

        using (var secondScope = tracing.BeginScope("Second handler", "B"))
        {
            using var command = CreateCommand("SELECT * FROM Flight WHERE Id = @p0");
            Executing(interceptor, command);
            Executed(interceptor, command);
            secondScope.EndWithSuccess();
        }

        var handlers = tracing.GetCurrentChain()!.Root!.Children!;
        handlers.Should().HaveCount(2);
        handlers[0].Children!.Should().ContainSingle(n => n.RepeatCount == 0);
        handlers[1].Children!.Should().ContainSingle(n => n.RepeatCount == 0);
    }

    [Fact]
    public void DifferentCommandShapes_InSameScope_ShouldKeepSeparateNodes()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Mixed", "Handler");

        using (var first = CreateCommand("INSERT INTO Flight (A) VALUES (@p0)"))
        {
            Executing(interceptor, first);
            Executed(interceptor, first);
        }
        using (var second = CreateCommand("INSERT INTO Route (B) VALUES (@p0)"))
        {
            Executing(interceptor, second);
            Executed(interceptor, second);
        }

        DatabaseChildrenOf(tracing).Should().HaveCount(2);
    }

    [Fact]
    public void AggregatedNode_ShouldCarryRepeatCountInResultAndFailureFlag()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Save batch", "Handler");

        using (var first = CreateCommand("INSERT INTO Flight (A) VALUES (@p0)"))
        {
            Executing(interceptor, first);
            Executed(interceptor, first);
        }
        using (var repeat = CreateCommand("INSERT INTO Flight (A) VALUES (@p0)"))
        {
            Executing(interceptor, repeat);
            interceptor.CommandFailed(repeat, new CommandErrorEventData(
                null!, null!, null!, repeat, "test", null, DbCommandMethod.ExecuteNonQuery,
                Guid.NewGuid(), Guid.NewGuid(), new InvalidOperationException("batch 2 failed"),
                false, true, DateTimeOffset.UtcNow,
                TimeSpan.FromMilliseconds(5), CommandSource.LinqQuery));
        }

        var node = DatabaseChildrenOf(tracing).Single();
        node.RepeatCount.Should().Be(1);
        node.Result.Should().Contain("×2");
        node.IsFailed.Should().BeTrue("a failed aggregated execution marks the node failed");
        node.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be("batch 2 failed", "aggregating a later failure must retain its diagnostic cause");
    }

    [Fact]
    public async Task Completion_InAnotherAsyncContext_ShouldCompleteTheCapturedNode()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var command = CreateCommand("SELECT 42");

        var chain = await Task.Run(() =>
        {
            using var parent = tracing.BeginScope("Origin", "Handler");
            Executing(interceptor, command);
            return tracing.GetCurrentChain()!;
        }, TestContext.Current.CancellationToken);

        tracing.GetCurrentChain().Should().BeNull();
        Executed(interceptor, command);
        Executed(interceptor, command); // A duplicate terminal callback must not count as another execution.

        var node = chain.Root!.Children!.Should().ContainSingle().Subject;
        node.EndTime.Should().NotBeNull();
        node.Result.Should().Contain("Success");
        node.RepeatCount.Should().Be(0);
    }

    [Fact]
    public void RepeatedCommands_CompletingOutOfOrder_ShouldPreserveFailureAndCount()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Parallel batch", "Handler");
        using var first = CreateCommand("INSERT INTO Flight (A) VALUES (@p0)");
        using var second = CreateCommand(first.CommandText);
        Executing(interceptor, first);
        Executing(interceptor, second);
        var exception = new InvalidOperationException("second command failed first");
        interceptor.CommandFailed(second, new CommandErrorEventData(
            null!, null!, null!, second, "test", null, DbCommandMethod.ExecuteNonQuery,
            Guid.NewGuid(), Guid.NewGuid(), exception, false, true, DateTimeOffset.UtcNow,
            TimeSpan.FromMilliseconds(5), CommandSource.LinqQuery));

        Executed(interceptor, first);

        var node = DatabaseChildrenOf(tracing).Should().ContainSingle().Subject;
        node.RepeatCount.Should().Be(1);
        node.IsFailed.Should().BeTrue();
        node.Exception.Should().BeSameAs(exception);
    }

    [Fact]
    public void Commands_WithSameLongPrefix_ShouldKeepSeparateNodes()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Queries", "Handler");
        var prefix = "SELECT " + new string(' ', 200);
        using var first = CreateCommand(prefix + "1");
        using var second = CreateCommand(prefix + "2");

        Executing(interceptor, first);
        Executed(interceptor, first);
        Executing(interceptor, second);
        Executed(interceptor, second);

        DatabaseChildrenOf(tracing).Should().HaveCount(2);
    }

    [Fact]
    public async Task ReaderCompletion_InAnotherAsyncContext_ShouldAttachToCapturedParentAndCompleteOnce()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var command = CreateCommand("SELECT 42");
        using var table = new DataTable();
        using var reader = table.CreateDataReader();
        var chain = await Task.Run(() =>
        {
            tracing.BeginTrace("Origin", "Handler");
            interceptor.ReaderExecuting(command, Data(command), default);
            return tracing.GetCurrentChain()!;
        }, TestContext.Current.CancellationToken);

        tracing.GetCurrentChain().Should().BeNull();
        interceptor.ReaderExecuted(command, ExecutedData(command), reader);
        var consumption = chain.Root!.Children!.Single(node => node.Database!.Phase == DatabaseTracePhase.ReaderConsume);
        consumption.Parent.Should().BeSameAs(chain.Root);
        consumption.Database!.PendingCount.Should().Be(1);
        consumption.DurationMs.Should().BeNull();
        using var replacedReader = table.CreateDataReader();
        var closing = new DataReaderClosingEventData(null!, null!, command, replacedReader, null,
            Guid.NewGuid(), ConnectionId, false, 0, 0, DateTimeOffset.UtcNow);
        interceptor.DataReaderClosing(command, closing, default);
        interceptor.DataReaderClosing(command, closing, default);
        consumption.Database.ExecutionCount.Should().Be(1);
        consumption.Database.PendingCount.Should().Be(0);
        consumption.IsFailed.Should().NotBeTrue();
        consumption.Result.Should().Be("Closed");
        tracing.GetCurrentChain().Should().BeNull();
    }

    [Fact]
    public void Aggregation_WhenOneExecutionStillPending_ShouldNotPublishACompletedWindowAsTheNodeDuration()
    {
        var tracing = CreateTracing();
        var interceptor = CreateInterceptor(tracing);
        using var parent = tracing.BeginScope("Batch", "Handler");
        using var first = CreateCommand("SELECT 42");
        using var second = CreateCommand("SELECT 42");
        Executing(interceptor, first);
        Executing(interceptor, second);
        Executed(interceptor, first);
        var node = DatabaseChildrenOf(tracing).Single();
        node.Database!.PendingCount.Should().Be(1);
        node.Database.ExecutionCount.Should().Be(1);
        node.Database.TotalDurationMs.Should().Be(5);
        node.Database.WindowDurationMs.Should().NotBeNull();
        node.DurationMs.Should().BeNull();
        Executed(interceptor, second);
        node.Database.PendingCount.Should().Be(0);
        node.Database.TotalDurationMs.Should().Be(10);
        node.DurationMs.Should().NotBeNull();
    }

    private static List<ChainTraceNode> DatabaseChildrenOf(IChainTracing tracing)
    {
        var parent = tracing.GetCurrentNode()!;
        return parent.Children!;
    }

    private static StubDbCommand CreateCommand(string commandText) => new(commandText);

    private static ChainTracingDbCommandInterceptor CreateInterceptor(AsyncLocalChainTracingService tracing)
    {
        return new ChainTracingDbCommandInterceptor(new DatabaseTraceRecorder(tracing),
            NullLogger<ChainTracingDbCommandInterceptor>.Instance);
    }

    private static void Executing(ChainTracingDbCommandInterceptor interceptor, StubDbCommand command)
    {
        interceptor.NonQueryExecuting(command, Data(command), new InterceptionResult<int>());
    }

    private static void Executed(ChainTracingDbCommandInterceptor interceptor, StubDbCommand command)
    {
        interceptor.NonQueryExecuted(command, ExecutedData(command), 42);
    }

    private static CommandEventData Data(StubDbCommand command)
    {
        return new CommandEventData(
            null!, null!, null!, command, "test", null, DbCommandMethod.ExecuteNonQuery,
            Guid.NewGuid(), ConnectionId, false, true,
            DateTimeOffset.UtcNow, CommandSource.LinqQuery);
    }

    private static CommandExecutedEventData ExecutedData(StubDbCommand command)
    {
        return new CommandExecutedEventData(
            null!, null!, null!, command, "test", null, DbCommandMethod.ExecuteNonQuery,
            Guid.NewGuid(), Guid.NewGuid(), 42, false, true,
            DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(5), CommandSource.LinqQuery);
    }

    private static AsyncLocalChainTracingService CreateTracing()
    {
        return new AsyncLocalChainTracingService(
            Options.Create(new ModuleChainTracingOption()),
            NullLogger<AsyncLocalChainTracingService>.Instance,
            new JsonSerializerOptionsProvider(new System.Text.Json.JsonSerializerOptions(), DateTimeWireFormat.Iso8601WallClock));
    }

    private sealed class StubDbCommand(string commandText) : DbCommand
    {
        public int TextReads { get; private set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText
        {
            get { TextReads++; return field; }
            set => field = value ?? string.Empty;
        } = commandText;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection { get; } = new StubParameterCollection();
        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new StubDbParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
        public override int ExecuteNonQuery() => 0;
        public override object? ExecuteScalar() => null;
    }

    private sealed class StubParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _parameters = [];
        public override int Count => _parameters.Count;
        public override object SyncRoot => ((ICollection)_parameters).SyncRoot;
        public override int Add(object? value) { _parameters.Add((DbParameter)value!); return _parameters.Count - 1; }
        public override void AddRange(Array values) { }
        public override void Clear() => _parameters.Clear();
        public override bool Contains(object? value) => _parameters.Contains((DbParameter)value!);
        public override bool Contains(string value) => false;
        public override void CopyTo(Array array, int index) { }
        public override IEnumerator GetEnumerator() => _parameters.GetEnumerator();
        public override int IndexOf(object? value) => _parameters.IndexOf((DbParameter)value!);
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object? value) => _parameters.Insert(index, (DbParameter)value!);
        public override void Remove(object? value) => _parameters.Remove((DbParameter)value!);
        public override void RemoveAt(int index) => _parameters.RemoveAt(index);
        public override void RemoveAt(string parameterName) { }
        protected override DbParameter GetParameter(int index) => _parameters[index];
        protected override DbParameter GetParameter(string parameterName) => throw new NotSupportedException();
        protected override void SetParameter(int index, DbParameter value) => _parameters[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => throw new NotSupportedException();
    }

    private sealed class StubDbParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string ParameterName { get; set; } = string.Empty;
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string SourceColumn { get; set; } = string.Empty;
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }
}
