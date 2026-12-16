using Microsoft.Extensions.Configuration;
using Monica.Logging.Extensions;
using Monica.Logging.Services.Support;
using Monica.Modules;
using Serilog;
using Serilog.Core;

namespace Monica.Logging.Providers.Serilog;

internal static class SerilogLoggingBootstrapper
{
    public static Logger CreateLogger(IConfiguration configuration, ModuleLoggingOption option)
    {
        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .ReadFrom.Configuration(configuration);

        if (option.CustomLoggerFactory is { } customLoggerFactory)
        {
            return customLoggerFactory(loggerConfiguration);
        }

        var configuredLogger = ApplyEnrichers(loggerConfiguration, option);
        configuredLogger = ApplySinks(configuredLogger, option);
        option.ConfigureLogger?.Invoke(configuredLogger);

        return configuredLogger.CreateLogger();
    }

    private static LoggerConfiguration ApplyEnrichers(LoggerConfiguration configuration, ModuleLoggingOption option)
    {
        if (option.EnableThreadIdEnricher)
        {
            configuration = configuration.Enrich.WithThreadId();
        }

        if (option.EnableThreadNameEnricher)
        {
            configuration = configuration.Enrich.WithThreadName();
        }

        return configuration;
    }

    private static LoggerConfiguration ApplySinks(LoggerConfiguration configuration, ModuleLoggingOption option)
    {
        if (option.EnableConsoleSink)
        {
            configuration = configuration.WriteTo.Async(sink =>
                sink.Console(outputTemplate: option.OutputTemplate));
        }

        if (option.EnableFileSink)
        {
            configuration = configuration.WriteTo.Async(sink =>
                sink.File(LogFileLocation.Resolve(option), outputTemplate: option.OutputTemplate,
                    fileSizeLimitBytes: option.FileSizeLimitBytes,
                    rollOnFileSizeLimit: option.RollOnFileSizeLimit,
                    rollingInterval: option.RollingInterval,
                    retainedFileCountLimit: option.RetainedFileCountLimit,
                    retainedFileTimeLimit: option.RetainedFileTimeLimit));
        }

        return configuration;
    }
}
