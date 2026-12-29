using Monica.DataChannel;

namespace Test.Monica.DataChannel.Support;

internal sealed record AppendOptions(string Suffix) : IChannelMiddlewareOptions
{
    public object GetDiagnostics() => new { Suffix };
}

internal sealed class AppendMiddleware(AppendOptions options) : IChannelMiddleware<string, string>
{
    public ValueTask<string> InvokeAsync(string message, ChannelContext context, CancellationToken token) =>
        new(message + options.Suffix);
}
