using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;

namespace Test.Monica.OpenTelemetry.Support;

/// <summary>Composes one real metrics host with a scenario-owned meter namespace.</summary>
/// <remarks>Use one factory per application so concurrent listeners cannot consume another scenario's instruments.</remarks>
internal class OpenTelemetryTestApplicationFactory(
    int samplesPerSeries = 4,
    int maxTagSetsPerInstrument = 8,
    TimeSpan? observableInterval = null,
    bool enableMinimalApi = false)
    : MonicaTestApplicationFactory<OpenTelemetryTestApplicationFactory>
{
    public string MeterName { get; } = $"Monica.UiScenarios.UnitTests.{Guid.NewGuid():N}";

    public string OtherMeterName => MeterName + ".Other";

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthorization(auth => auth.ForGroup(OpenTelemetryPermissions.Group).AllowAnonymous());
        builder.ConfigureModuleSystem(options =>
        {
            options.AutoAddMonicaHttpListener = false;
            options.EnableMinimalApiByDefault = false;
        });
        builder.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
        builder.AddOpenTelemetry(options =>
        {
            options.ResourceServiceName = "OpenTelemetry behavior test host";
            options.EnableMinimalApi = enableMinimalApi;
            options.MeterPatterns = [MeterName + "*"];
            options.IncludeInstrumentationMetersInProcessCollector = false;
            options.IncludeAspNetCoreInstrumentation = false;
            options.IncludeHttpClientInstrumentation = false;
            options.IncludeRuntimeInstrumentation = false;
            options.SamplesPerSeries = samplesPerSeries;
            options.MaxTagSetsPerInstrument = maxTagSetsPerInstrument;
            options.ObservableInstrumentInterval = observableInterval ?? TimeSpan.FromDays(1);
        }).UseInProcessCollector();
    }
}
