using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Logging.UI.Pages;
using Monica.Core.Results;
using Monica.Logging.UI.UILogging.State;
using Monica.Logging.UI.UILogging.Support;
using Monica.Logging.UI.Localization;
using Monica.UI.Shell.Models;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleLoggingUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the Console log monitor, file catalog and raw file download endpoint to a web host.
        /// Grant Logging.View for both pages and Logging.Download for file downloads and reader exports.
        /// </summary>
        public ModuleRegistration<ModuleLoggingUI, ModuleLoggingUIOption> AddLoggingUI(
            Action<ModuleLoggingUIOption>? action = null)
        {
            return builder.AddModule<ModuleLoggingUI, ModuleLoggingUIOption>(action);
        }
    }
}

/// <summary>
/// Logging UI module implementation
/// </summary>
public class ModuleLoggingUI : MonicaModule<ModuleLoggingUIOption>, IWebHostRequiredModule, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(LoggingPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(LoggingPermissions.View, PermissionTraits.Sensitive);
                permissions.Read(LoggingPermissions.Download, PermissionTraits.Sensitive);
            }, typeof(ModuleLoggingUI)));
        module.Require<ModuleLogging>();
        module.Require<ModuleResultEnvelope>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<LoggingResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<LoggingResource>(
                    "Monica.Logging.UI.Logging", "Navigation:Category", 30,
                    parentId: BuiltInNavigationCategoryIds.Monitor,
                    icon: MoIcons.FileText);

                registry.AddPage<UILoggingMonitorPage>(new()
                {
                    Title = UIRegistryText.Localized<LoggingResource>("Pages:LoggingMonitor:Title"),
                    Description = UIRegistryText.Localized<LoggingResource>("Pages:LoggingMonitor:Description"),
                    RequiredPermissions = [LoggingPermissions.View],
                    Navigation = [new(category, MoIcons.FileText, 30)]
                });
                registry.AddPage<UILoggingFilesPage>(new()
                {
                    Title = UIRegistryText.Localized<LoggingResource>("Pages:LoggingFiles:Title"),
                    Description = UIRegistryText.Localized<LoggingResource>("Pages:LoggingFiles:Description"),
                    RequiredPermissions = [LoggingPermissions.View],
                    Navigation = [new(category, MoIcons.FolderOpen, 31)]
                });
            }));
    }

    public override void ConfigureServices(ModuleContext<ModuleLoggingUIOption> context)
    {
        var services = context.Services;
        services.AddSingleton<LogFileQueryService>();
        services.AddSingleton<LogReadingSessionFactory>();
        services.AddScoped<LoggingWorkspaceSession>();
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleLoggingUIOption> context)
    {
        context.RequireWebApplication().MapGet("/logging-ui/files/{*filePath}",
            async ([FromRoute] string filePath, [FromServices] LogFileQueryService files, HttpContext httpContext) =>
            {
                var result = await files.OpenFileAsync(filePath, httpContext.RequestAborted);
                if (result.IsFailure())
                {
                    return Result.FromFailure(result).GetResponse();
                }
                if (result.Data is not { } stream)
                {
                    return Result.Failure("The log file could not be opened.", ResultStatus.InternalError).GetResponse();
                }

                httpContext.Response.RegisterForDisposeAsync(stream);
                var downloadLength = stream.Length;
                var downloadName = Path.GetFileName(filePath);
                // Read only the initial extent. A live log can grow or shrink during transmission,
                // so do not advertise a fixed Content-Length that may disagree with the response body.
                return Results.Stream(
                    output => StreamCopyOperation.CopyToAsync(
                        stream, output, downloadLength, httpContext.RequestAborted),
                    "text/plain",
                    downloadName);
            })
            .WithMonicaEndpoint(MonicaEndpointKind.Ui)
            .WithMetadata(new OperationalAccessContract())
            .ExcludeFromDescription()
            .RequirePermission(LoggingPermissions.Download)
            .WithName("下载日志文件")
            .WithSummary("下载日志文件")
            .WithDescription("下载指定的日志文件");
    }
}

/// <summary>
/// Configures the log monitor and catalog. The host's UI endpoint port policy applies to raw file downloads.
/// Retained and visible exports are produced inside the requesting circuit.
/// </summary>
public class ModuleLoggingUIOption : ModuleOptions<ModuleLoggingUI>
{
    /// <summary>
    /// Number of complete physical lines read initially, default 500 and clamped to the effective display limit.
    /// </summary>
    public int DefaultFetchLines { get; set; } = 500;

    /// <summary>
    /// Maximum visible physical lines; default 5,000 and clamped to at least one. Readers retain twice this many raw lines.
    /// </summary>
    public int MaxDisplayLines { get; set; } = 5000;

    /// <summary>
    /// Reader polling interval; default one second. Must be positive and at most 4,294,967,294 milliseconds; positive sub-millisecond values are clamped to one millisecond.
    /// </summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Capture only matches is enabled by default
    /// </summary>
    public bool DefaultOnlyCapture { get; set; } = true;

    /// <summary>
    /// Default number of optional screen log lines
    /// </summary>
    public IReadOnlyList<int> PresetLineCounts { get; set; } = new[] { 200, 500, 1000, 2500, 5000 };

    /// <summary>
    /// Explicit UI inspection directory. Defaults to the resolved Logging file sink directory; custom logger factories must configure their own inspection path.
    /// </summary>
    public string? LogDirectory { get; set; }
}
