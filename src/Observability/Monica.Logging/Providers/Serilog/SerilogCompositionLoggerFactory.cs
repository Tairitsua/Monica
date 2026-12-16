using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Extensions.Logging;

namespace Monica.Logging.Providers.Serilog;

/// <summary>Owns the logger until the host materializes its provider, including on composition failure.</summary>
internal sealed class SerilogCompositionLoggerFactory(Logger logger) : ILoggerFactory
{
    private readonly SerilogLoggerFactory _factory = new(logger, dispose: false);
    private bool _transferred;

    public ILoggerProvider CreateHostProvider()
    {
        var provider = new SerilogLoggerProvider(logger, dispose: true);
        _transferred = true;
        return provider;
    }

    public ILogger CreateLogger(string categoryName) => _factory.CreateLogger(categoryName);

    public void AddProvider(ILoggerProvider provider) => _factory.AddProvider(provider);

    public void Dispose()
    {
        _factory.Dispose();
        if (!_transferred)
            logger.Dispose();
    }
}
