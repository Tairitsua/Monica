namespace Monica.OpenTelemetry.InProcessCollector.Models;

/// <summary>
/// Per-process, in-memory metric snapshot collected by Monica.OpenTelemetry.
/// </summary>
public sealed class OpenTelemetrySnapshot
{
    /// <summary>
    /// Gets the service name configured for the OpenTelemetry resource.
    /// </summary>
    public required string ResourceServiceName { get; init; }

    /// <summary>
    /// Gets the optional service version configured for the OpenTelemetry resource.
    /// </summary>
    public string? ResourceServiceVersion { get; init; }

    /// <summary>
    /// Gets the optional deployment environment configured for the OpenTelemetry resource.
    /// </summary>
    public string? DeploymentEnvironment { get; init; }

    /// <summary>
    /// Gets the UTC timestamp when the snapshot was built.
    /// </summary>
    public DateTimeOffset TimestampUtc { get; init; }

    /// <summary>
    /// Gets the meter name patterns used by the in-process collector.
    /// </summary>
    public IReadOnlyList<string> MeterPatterns { get; init; } = [];

    /// <summary>
    /// Gets the effective maximum retained samples per tag set, with a minimum of one.
    /// </summary>
    public int SamplesPerSeries { get; init; }

    /// <summary>
    /// Gets the effective maximum retained tag sets per instrument, with a minimum of zero.
    /// </summary>
    public int MaxTagSetsPerInstrument { get; init; }

    /// <summary>
    /// Gets the effective cadence of local observable-instrument callbacks, independent of dashboard reads.
    /// The collector uses one second when the configured interval is non-positive.
    /// </summary>
    public TimeSpan ObservableInstrumentInterval { get; init; }

    /// <summary>
    /// Gets all retained instrument snapshots grouped by meter name.
    /// </summary>
    public IReadOnlyList<InstrumentSnapshot> Instruments { get; init; } = [];

    /// <summary>
    /// Gets whether any instrument hit the tag-set bound.
    /// </summary>
    public bool HasOverflow => Instruments.Any(static instrument => instrument.Overflow);
}
