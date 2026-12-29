using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Logging.Providers.Serilog;
using Serilog;
using Serilog.Core;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>Registers the host's Serilog provider and optional ASP.NET Core HTTP logging.</summary>
public static class ModuleLoggingBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds Serilog alongside the host's existing logging providers. Configure shared levels under Logging:LogLevel.
        /// </summary>
        public ModuleRegistration<ModuleLogging, ModuleLoggingOption> AddLogging(
            Action<ModuleLoggingOption>? action = null)
        {
            return builder.AddModule<ModuleLogging, ModuleLoggingOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleLogging, ModuleLoggingOption> registration)
    {
        /// <summary>
        /// Adds a single post-routing HTTP summary at Information level. Only the method, path, status and
        /// duration are collected by default. Explicitly allow header values and bound any body capture
        /// in <paramref name="configure"/>. Endpoint metadata can further restrict collection.
        /// </summary>
        public ModuleRegistration<ModuleLogging, ModuleLoggingOption> AddHttpLogging(
            Action<HttpLoggingOptions>? configure = null)
        {
            return registration
                .RequireWebHost("HTTP logging requires the ASP.NET Core request pipeline.")
                .ConfigureBuilder(context => context.HostApplicationBuilder.Logging.AddFilter(
                    "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware", LogLevel.Information))
                .ConfigureServices(context => context.Services.AddHttpLogging(options =>
                {
                    options.CombineLogs = true;
                    options.LoggingFields = HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath
                        | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
                    options.RequestHeaders.Clear();
                    options.ResponseHeaders.Clear();
                    configure?.Invoke(options);
                }))
                .ConfigureApplicationBuilder(context => context.ApplicationBuilder.UseHttpLogging(),
                    ModuleWebStage.AfterAuthorization);
        }
    }
}

/// <summary>Contributes Serilog to the native host logger factory without replacing other providers.</summary>
public class ModuleLogging : MonicaModule<ModuleLoggingOption>, IWebModule
{
    /// <inheritdoc />
    public override void ConfigureBuilder(ModuleBuilderContext<ModuleLoggingOption> context)
    {
        var builder = context.HostApplicationBuilder;
        if (Option.EnableConsoleSink)
        {
            var console = builder.Services.FirstOrDefault(descriptor =>
                descriptor.ServiceType == typeof(ILoggerProvider) && !descriptor.IsKeyedService &&
                descriptor.ImplementationType == typeof(ConsoleLoggerProvider));
            if (console is not null)
                builder.Services.Remove(console);
        }

        var composition = new SerilogCompositionLoggerFactory(
            SerilogLoggingBootstrapper.CreateLogger(builder.Configuration, Option));
        UseCompositionLoggerFactory(composition);
        builder.Services.AddSingleton<ILoggerProvider>(_ => composition.CreateHostProvider());
    }
}

/// <summary>
/// Configures the host-owned Serilog provider. The default asynchronous sinks may drop events when
/// their queues fill. Use Logging:LogLevel for shared category levels and Serilog for sink-side restrictions.
/// </summary>
public class ModuleLoggingOption : ModuleOptions<ModuleLogging>
{
    /// <summary>
    /// Replaces the default enrichers, sinks and ConfigureLogger hook. The host owns the returned logger.
    /// Set EnableConsoleSink to false to retain the built-in Microsoft console provider.
    /// </summary>
    public Func<LoggerConfiguration, Logger>? CustomLoggerFactory { get; set; }

    /// <summary>
    /// Adds filters, enrichers, or sinks after Monica's default logger configuration, before the host-owned
    /// logger is created. Defaults to <see langword="null"/>. Do not create or dispose a logger in this callback.
    /// This callback is not used when <see cref="CustomLoggerFactory"/> replaces the default configuration.
    /// </summary>
    public Action<LoggerConfiguration>? ConfigureLogger { get; set; }

    /// <summary>Default text layout with the original category and the current activity's trace and span IDs.</summary>
    public string OutputTemplate { get; set; } =
        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} TID{ThreadId}] [{TraceId}/{SpanId}] {SourceContext} {Message:lj}{NewLine}{Exception}";

    /// <summary>Enables the asynchronous console sink by default, replacing the built-in console provider.</summary>
    public bool EnableConsoleSink { get; set; } = true;

    /// <summary>Enables the asynchronous rolling file sink by default.</summary>
    public bool EnableFileSink { get; set; } = true;

    /// <summary>
    /// Sets the explicit log file path including file name. When specified, <see cref="LogDirectory"/> and
    /// <see cref="LogFileName"/> are ignored.
    /// </summary>
    public string? LogFilePath { get; set; }

    /// <summary>Base directory for the default file sink. Logs is appended before LogFileName; defaults to AppContext.BaseDirectory.</summary>
    public string? LogDirectory { get; set; }

    /// <summary>File name beneath the Logs child directory; defaults to the entry assembly name with a .log extension, or Monica.log without an entry assembly.</summary>
    public string LogFileName { get; set; } = $"{Assembly.GetEntryAssembly()?.GetName().Name ?? "Monica"}.log";

    /// <summary>Maximum file size before writes stop or roll. Defaults to one GiB; null removes the size limit.</summary>
    public long? FileSizeLimitBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Whether reaching the size limit starts another file. Defaults to true to continue writing at the limit.</summary>
    public bool RollOnFileSizeLimit { get; set; } = true;

    /// <summary>Time-based file rolling interval. Defaults to Infinite, which disables time-based rolling.</summary>
    public RollingInterval RollingInterval { get; set; } = RollingInterval.Infinite;

    /// <summary>Maximum retained log-file count, including the current file. Defaults to 31; null removes the count limit.</summary>
    public int? RetainedFileCountLimit { get; set; } = 31;

    /// <summary>Optional age limit for retained files. Defaults to null. The file sink enforces retention when opening or rolling files.</summary>
    public TimeSpan? RetainedFileTimeLimit { get; set; }

    /// <summary>Includes the managed thread name when available. Disabled by default.</summary>
    public bool EnableThreadNameEnricher { get; set; }

    /// <summary>Includes the managed thread ID by default.</summary>
    public bool EnableThreadIdEnricher { get; set; } = true;
}
