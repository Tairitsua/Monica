using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Services;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class ModuleDiagnosticsExportBoundaryTests
{
    private const string RAW_FAILURE_SENTINEL = "raw-export-failure-sentinel";
    private const string RAW_PATH_SENTINEL = @"D:\private\module-diagnostics-secret.txt";

    [Fact]
    public void CreateExport_WhenRegistrationFailsWithPrivateDetails_ShouldOmitRawDetails()
    {
        var builder = Host.CreateApplicationBuilder();
        Action register = () => builder.AddMonicaWithTestDiscovery(typeof(ModuleDiagnosticsExportBoundaryTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core"), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options
                .ExcludeDefault()
                .Add(typeof(ModuleDiagnosticsExportBoundaryTests).Assembly));
            monica.AddAuthorization(auth => auth.For(ModuleSystemPermissions.View).AllowAnonymous());
            monica.AddModuleSystem();
            monica.AddModule<ExportFailureProbeModule, ExportFailureProbeOption>(options =>
            {
                options.FailureMessage = $"{RAW_FAILURE_SENTINEL}: {RAW_PATH_SENTINEL}";
            });
        });

        register.Should().Throw<ModuleRegistrationException>();
        var application = ((IHostApplicationBuilder)builder).Properties.Values.OfType<MonicaApplication>().Single();
        var rawFailure = application.Profiling.GetCompositionPerformance().StartupWorkItems
            .Single(work => work.Name == ExportFailureProbeModule.WORK_NAME)
            .ErrorMessage;
        var diagnostics = new ModuleDiagnosticsService(
            application, Options.Create(new ModuleSystemOption()), builder.Environment);
        var inventory = diagnostics.GetAssemblyInventory();
        var export = diagnostics.CreateExport();

        rawFailure.Should().Contain(RAW_FAILURE_SENTINEL).And.Contain(RAW_PATH_SENTINEL);
        var assemblyPath = inventory.Assemblies
            .Single(assembly => assembly.Name == typeof(ModuleDiagnosticsExportBoundaryTests).Assembly.GetName().Name)
            .Location;
        assemblyPath.Should().NotBeNullOrWhiteSpace();
        export.Outcome.Should().Be(
            global::Monica.Core.Modularity.Diagnostics.Models.ModuleCompositionOutcome.Failed);

        var json = JsonSerializer.Serialize(export);
        json.Should().NotContain(RAW_FAILURE_SENTINEL);
        json.Should().NotContain(JsonValue(RAW_PATH_SENTINEL));
        json.Should().NotContain(JsonValue(assemblyPath!));
        json.Should().NotContain("StackTrace");
        json.Should().NotContain("OptionTypeName");
    }

    private static string JsonValue(string value)
    {
        var serialized = JsonSerializer.Serialize(value);
        return serialized[1..^1];
    }
}

internal sealed class ExportFailureProbeModule : MonicaModule<ExportFailureProbeOption>
{
    internal const string WORK_NAME = "sanitized-export-failure";

    public override void ValidateOptions(ExportFailureProbeOption options, string? profileName)
    {
        UseCompositionLoggerFactory(NullLoggerFactory.Instance);
    }

    public override void ConfigureServices(ModuleContext<ExportFailureProbeOption> context)
    {
        ScheduleStartupWork(
            WORK_NAME,
            () => throw new InvalidOperationException(Option.FailureMessage));
    }
}

internal sealed class ExportFailureProbeOption : ModuleOptions<ExportFailureProbeModule>
{
    internal string FailureMessage { get; set; } = string.Empty;
}
