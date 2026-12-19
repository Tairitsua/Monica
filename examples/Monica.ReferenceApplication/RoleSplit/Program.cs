using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Identity;
using Monica.Core.Results;
using Platform.Protocol.Domains.Ordering;
using static OrderingHost;

const string route = "/_monica/internal/v1/" + BACKLOG;

if (args is ["reports", var port])
{
    // The parent supplies disposable credentials over stdin and closes it to stop this process.
    var keys = new Credentials(Console.ReadLine()!, Console.ReadLine()!);
    await using var reporting = await StartAsync("reports", keys, int.Parse(port));
    Console.WriteLine($"READY {reporting.Urls.Single()}");
    await Console.In.ReadLineAsync();
    await reporting.StopAsync();
    return;
}

var credentials = new Credentials(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
    Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

await using (var combined = await StartAsync("combined", credentials))
{
    await CheckBacklogAsync(combined, 2);
    await combined.StopAsync();
}

using var peer = new ReportingProcess(credentials);
var uri = await peer.StartAsync();
await using var caller = await StartAsync("orders", credentials, uri.Port);
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
await CheckReceiverAsync(new Uri(caller.Urls.Single()), HttpStatusCode.NotFound);
await CheckReceiverAsync(uri, HttpStatusCode.Forbidden);
await CheckReceiverAsync(uri, HttpStatusCode.Forbidden, "wrong");
await CheckReceiverAsync(uri, HttpStatusCode.Unauthorized, credentials.PeerToken);

await CheckBacklogAsync(caller, 3);
peer.Stop();
await CheckBacklogAsync(caller, null);
await peer.StartAsync(uri);
await CheckBacklogAsync(caller, 3);
await caller.StopAsync();

async Task CheckReceiverAsync(Uri endpoint, HttpStatusCode expected, string? peerToken = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, route));
    if (peerToken != null) request.Headers.Add(PEER_HEADER, peerToken);
    using var response = await http.SendAsync(request);
    if (response.StatusCode != expected)
        throw new InvalidOperationException($"{endpoint} returned {response.StatusCode}, expected {expected}.");
}

static async Task CheckBacklogAsync(WebApplication app, int? expected)
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;
    using var caller = services.GetRequiredService<CallerPrincipalScope>()
        .Use(services.GetRequiredService<ISystemUserManager>().GetCurSystemUserPrinciple());
    var result = await services.GetRequiredService<IOrderingQueryApi>().GetOrderBacklogAsync();
    Console.WriteLine($"Caller {Environment.ProcessId}: {result.Status}, drafts = {result.Data?.DraftOrders.ToString() ?? "unavailable"}.");
    if (result.Status != (expected == null ? ResultStatus.ServiceUnavailable : ResultStatus.Ok)
        || result.Data?.DraftOrders != expected)
        throw new InvalidOperationException($"Expected {expected?.ToString() ?? "an unavailable owner"}. {result.Message}");
}

internal sealed record Credentials(string SigningKey, string PeerToken);

internal sealed class ReportingProcess(Credentials credentials) : IDisposable
{
    private readonly Process _process = new()
    {
        StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        }
    };

    internal async Task<Uri> StartAsync(Uri? endpoint = null)
    {
        var args = _process.StartInfo.ArgumentList;
        args.Clear();
        args.Add(Assembly.GetExecutingAssembly().Location);
        args.Add("reports");
        args.Add((endpoint?.Port ?? 0).ToString());
        _process.Start();
        await _process.StandardInput.WriteLineAsync(credentials.SigningKey);
        await _process.StandardInput.WriteLineAsync(credentials.PeerToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await _process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
        {
            if (!line.StartsWith("READY ", StringComparison.Ordinal)) continue;
            Console.WriteLine($"Reporting {_process.Id} on {line[6..]}");
            _ = _process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            return new Uri(line[6..]);
        }
        throw new InvalidOperationException("Reporting exited before startup.");
    }

    internal void Stop()
    {
        if (_process.HasExited) return;
        _process.StandardInput.Close();
        if (!_process.WaitForExit(30_000))
        {
            _process.Kill();
            _process.WaitForExit();
            throw new TimeoutException("Reporting did not stop after its input closed.");
        }
    }

    public void Dispose()
    {
        Stop();
        _process.Dispose();
    }
}
