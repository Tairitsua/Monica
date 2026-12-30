using AwesomeAssertions;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Models;
using Monica.ChainTracing.Providers.Execution;
using Xunit;

namespace Test.Monica.ChainTracing;

public sealed class ChainTracingExecutionBehaviorTests
{
    [Theory]
    [InlineData(ResultStatus.Ok)]
    [InlineData(ResultStatus.Created)]
    public async Task ExecuteAsync_WhenResultIsSuccessfulEnvelope_ShouldCompleteSuccessfulTrace(ResultStatus status)
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, Result<string>>(tracing);
        var expected = Result.Success<string>("payload");
        expected.Status = status;
        expected.Message = "done";

        var result = await behavior.ExecuteAsync(
            CreateContext<LocalComponent, Result<string>>(),
            () => Task.FromResult(expected));

        result.Should().BeSameAs(expected);
        tracing.BeginCount.Should().Be(1);
        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeTrue();
        tracing.EndResult.Should().Contain($"String({status})");
        tracing.EndResult.Should().Contain("[done]");
        tracing.EndException.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WhenResultIsFailedEnvelope_ShouldCompleteFailedTrace()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, Result<string>>(tracing);
        var expected = Result.Failure<string>("invalid", ResultStatus.BadRequest);

        var result = await behavior.ExecuteAsync(
            CreateContext<LocalComponent, Result<string>>(),
            () => Task.FromResult(expected));

        result.Should().BeSameAs(expected);
        tracing.EndSuccess.Should().BeFalse();
        tracing.EndResult.Should().Contain("String(BadRequest)");
        tracing.EndException.Should().BeNull();
    }

    [Theory]
    [InlineData(ResultStatus.Unknown)]
    [InlineData((ResultStatus)460)]
    public async Task ExecuteAsync_WhenStatusIsInvalid_ShouldRecordFailureAndPreserveResult(ResultStatus status)
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, Result<string>>(tracing);
        var expected = new Result<string> { Status = status };

        var result = await behavior.ExecuteAsync(
            CreateContext<LocalComponent, Result<string>>(),
            () => Task.FromResult(expected));

        result.Should().BeSameAs(expected);
        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeFalse();
        tracing.EndException.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WhenTerminalThrows_ShouldCompleteTraceWithSameExceptionAndRethrow()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, Result<string>>(tracing);
        var expected = new InvalidOperationException("terminal failed");

        var action = () => behavior.ExecuteAsync(
            CreateContext<LocalComponent, Result<string>>(),
            () => Task.FromException<Result<string>>(expected));

        (await action.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(expected);
        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeFalse();
        tracing.EndException.Should().BeSameAs(expected);
    }

    [Fact]
    public async Task ExecuteAsync_WhenResultIsNotEnvelope_ShouldCompleteSuccessfulTrace()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, string>(tracing);

        var result = await behavior.ExecuteAsync(
            CreateContext<LocalComponent, string>(),
            () => Task.FromResult("result"));

        result.Should().Be("result");
        tracing.BeginCount.Should().Be(1);
        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WhenOutcomeReportsFailure_ShouldCompleteFailedTrace()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, FailedOutcome>(tracing);

        await behavior.ExecuteAsync(
            CreateContext<LocalComponent, FailedOutcome>(),
            () => Task.FromResult(new FailedOutcome()));

        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WhenCanceled_ShouldRetainCancellationAndRethrow()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, ExecutionUnit>(tracing);
        var expected = new OperationCanceledException("canceled");

        var action = () => behavior.ExecuteAsync(
            CreateContext<LocalComponent, ExecutionUnit>(),
            () => Task.FromException<ExecutionUnit>(expected));

        (await action.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(expected);
        tracing.EndCount.Should().Be(1);
        tracing.EndSuccess.Should().BeFalse();
        tracing.EndException.Should().BeSameAs(expected);
        tracing.EndResult.Should().Contain("canceled");
    }

    [Fact]
    public async Task ExecuteAsync_WhenForwardingARemoteResult_ShouldNotMergeTheCallTwice()
    {
        var tracing = new TrackingChainTracing();
        var behavior = new ChainTracingExecutionBehavior<string, Result<string>>(tracing);
        var expected = Result.Success<string>("remote result");
        expected.SetMetadata(ResultMetadataKeys.RemoteService, "orders");

        var result = await behavior.ExecuteAsync(
            CreateContext<LocalComponent, Result<string>>(),
            () => Task.FromResult(expected));

        result.Should().BeSameAs(expected);
        tracing.MergedResponse.Should().BeNull();
        tracing.CallOrder.Should().Equal("begin", "end");
    }

    private static ExecutionContext<string> CreateContext<TComponent, TResult>()
    {
        var method = typeof(TComponent).GetMethod(nameof(LocalComponent.Execute))!;
        var descriptor = ExecutionDescriptor.ForMethod<string, TResult>(
            new ExecutionPoint("test.chain-tracing"),
            typeof(TComponent),
            method,
            isBusinessOperation: true,
            transactionMode: ExecutionTransactionMode.Automatic);
        return new ExecutionContext<string>(
            descriptor,
            "input",
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed class TrackingChainTracing : IChainTracing
    {
        private const string TRACE_ID = "test-trace";
        private bool _containsTrace;

        public int BeginCount { get; private set; }

        public int EndCount { get; private set; }

        public bool? EndSuccess { get; private set; }

        public string? EndResult { get; private set; }

        public Exception? EndException { get; private set; }

        public EChainTracingType BeginType { get; private set; }

        public IResultEnvelope? MergedResponse { get; private set; }

        public List<string> CallOrder { get; } = [];

        public string BeginTrace(
            string operation,
            string? handler,
            object? extraInfo = null,
            EChainTracingType type = EChainTracingType.Unknown)
        {
            BeginCount++;
            BeginType = type;
            _containsTrace = true;
            CallOrder.Add("begin");
            return TRACE_ID;
        }

        public void EndTrace(
            string traceId,
            string? result = null,
            bool success = true,
            Exception? exception = null,
            object? extraInfo = null)
        {
            traceId.Should().Be(TRACE_ID);
            EndCount++;
            EndSuccess = success;
            EndResult = result;
            EndException = exception;
            _containsTrace = false;
            CallOrder.Add("end");
        }

        public bool ContainsTrace(string traceId)
        {
            return _containsTrace && traceId == TRACE_ID;
        }

        public ChainTraceContext? GetCurrentChain()
        {
            return null;
        }

        public ChainTraceNode? GetCurrentNode()
        {
            return null;
        }

        public void MergeRemoteChain(string traceId, IResultEnvelope remoteRes)
        {
            traceId.Should().Be(TRACE_ID);
            MergedResponse = remoteRes;
            CallOrder.Add("merge");
        }

        public void Init()
        {
        }
    }

    private sealed class LocalComponent
    {
        public void Execute()
        {
        }
    }

    private sealed class FailedOutcome : IExecutionOutcome
    {
        public bool IsFailure => true;
    }
}
