using System.Diagnostics;
using System.Diagnostics.Metrics;
using Monica.Core.ExceptionHandling.Exceptions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;

namespace Monica.Core.Execution.Metrics;

/// <summary>Standard instruments for business work crossing the typed execution pipeline.</summary>
public static class ExecutionMetricNames
{
    /// <summary>Meter shared by application operations, handlers, jobs and other business execution points.</summary>
    public const string MeterName = "Monica.Execution";

    /// <summary>Number of finished invocations by execution point and outcome.</summary>
    public const string Executions = "monica.execution.executions";

    /// <summary>Elapsed seconds for the same invocations, including short circuits and failed attempts.</summary>
    public const string Duration = "monica.execution.duration";
}

internal sealed class ExecutionMetrics
{
    private const string COMPLETED = "completed";
    private const string REJECTED = "rejected";
    private const string CANCELED = "canceled";
    private const string FAILED = "failed";
    private const string POINT_TAG = "point";
    private const string OUTCOME_TAG = "outcome";

    private readonly Counter<long> _executions;
    private readonly Histogram<double> _duration;

    public ExecutionMetrics(IMeterFactory factory)
    {
        var meter = factory.Create(ExecutionMetricNames.MeterName);
        _executions = meter.CreateCounter<long>(ExecutionMetricNames.Executions, "{execution}", "Finished business executions.");
        _duration = meter.CreateHistogram<double>(ExecutionMetricNames.Duration, "s", "Business execution duration.");
    }

    public bool IsEnabled(ExecutionDescriptor descriptor) =>
        descriptor.IsBusinessOperation && (_executions.Enabled || _duration.Enabled);

    public async Task<TResult> MeasureAsync<TResult>(ExecutionDescriptor descriptor, ExecutionDelegate<TResult> next)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = FAILED;
        try
        {
            var result = await next().ConfigureAwait(false);
            outcome = result switch
            {
                IResultEnvelope { Status: ResultStatus.Ok or ResultStatus.Created } => COMPLETED,
                IResultEnvelope envelope when (int)envelope.Status is >= 400 and < 500 => REJECTED,
                IResultEnvelope or IExecutionOutcome { IsFailure: true } => FAILED,
                _ => COMPLETED
            };
            return result;
        }
        catch (OperationCanceledException)
        {
            outcome = CANCELED;
            throw;
        }
        catch (BusinessException exception) when ((int)exception.ResultStatus is >= 400 and < 500)
        {
            outcome = REJECTED;
            throw;
        }
        finally
        {
            var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            var point = new KeyValuePair<string, object?>(POINT_TAG, descriptor.Point.Value);
            var result = new KeyValuePair<string, object?>(OUTCOME_TAG, outcome);
            _executions.Add(1, point, result);
            _duration.Record(seconds, point, result);
        }
    }
}
