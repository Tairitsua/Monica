using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Utilities.UI.Connectivity.Models;

namespace Monica.Utilities.UI.Connectivity.Services;

/// <summary>
/// Executes DNS, ICMP, TCP, and optional HTTP or HTTPS probes for the utilities toolbox.
/// </summary>
public sealed class ConnectivityProbeService(IOptions<ModuleUtilitiesOption> options)
{
    internal const string PROBE_USER_AGENT = "Monica.Utilities/0.1";

    private static readonly ProductInfoHeaderValue s_probeUserAgent = ProductInfoHeaderValue.Parse(PROBE_USER_AGENT);
    private static readonly HttpMethod s_httpMethod = HttpMethod.Get;
    private readonly ModuleUtilitiesOption _option = options.Value;

    /// <summary>
    /// Runs the requested connectivity probe and returns a structured diagnostic result.
    /// </summary>
    /// <param name="request">Probe request supplied by the caller.</param>
    /// <param name="cancellationToken">Cancellation token that aborts the probe.</param>
    /// <returns>A structured result describing DNS, ICMP, TCP, and optional HTTP outcomes.</returns>
    public async Task<ConnectivityProbeResult> ProbeAsync(
        ConnectivityProbeRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalized = request.Normalize(
            _option.DefaultProbeTimeoutMilliseconds,
            _option.MaximumProbeTimeoutMilliseconds,
            _option.DefaultHttpRequestPath);

        var port = normalized.Port;
        var endpoint = normalized.FormatEndpoint();
        var startedAt = DateTimeOffset.UtcNow;
        var totalWatch = Stopwatch.StartNew();

        var (resolvedAddresses, resolutionError) = await ResolveAddressesAsync(normalized.Host, cancellationToken);

        ConnectivityPingProbeResult? pingResult = null;
        ConnectivityTcpProbeResult? tcpResult = null;
        ConnectivityHttpProbeResult? httpResult = null;

        if (normalized.ProbeKind == ConnectivityProbeKind.Ping)
        {
            pingResult = await ProbePingAsync(normalized, cancellationToken);
        }
        else
        {
            tcpResult = await ProbeTcpAsync(
                normalized.Host,
                port!.Value,
                normalized.TimeoutMilliseconds,
                cancellationToken);

            if (normalized.ProbeKind is ConnectivityProbeKind.Http or ConnectivityProbeKind.Https)
            {
                httpResult = tcpResult.Succeeded
                    ? await ProbeHttpAsync(normalized, cancellationToken)
                    : new ConnectivityHttpProbeResult(
                        false,
                        s_httpMethod.Method,
                        normalized.BuildHttpUri().ToString(),
                        null,
                        null,
                        null,
                        null,
                        "HTTP request was skipped because the TCP handshake did not complete.");
            }
        }

        totalWatch.Stop();

        var succeeded = normalized.ProbeKind switch
        {
            ConnectivityProbeKind.Ping => pingResult is { Succeeded: true },
            ConnectivityProbeKind.Tcp => tcpResult is { Succeeded: true },
            _ => tcpResult is { Succeeded: true } && httpResult is { Succeeded: true }
        };

        return new ConnectivityProbeResult(
            normalized.Host,
            endpoint,
            normalized.ProbeKind,
            port,
            normalized.TimeoutMilliseconds,
            startedAt,
            totalWatch.ElapsedMilliseconds,
            succeeded,
            resolvedAddresses,
            resolutionError,
            pingResult,
            tcpResult,
            httpResult);
    }

    private static async Task<(IReadOnlyList<string> Addresses, string? Error)> ResolveAddressesAsync(
        string host,
        CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var ipAddress))
        {
            return ([ipAddress.ToString()], null);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
            var values = addresses
                .Select(p => p.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (values, null);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return ([], ex.Message);
        }
    }

    private static async Task<ConnectivityTcpProbeResult> ProbeTcpAsync(
        string host,
        int port,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        using var tcpClient = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMilliseconds);
        var watch = Stopwatch.StartNew();

        try
        {
            await tcpClient.ConnectAsync(host, port, timeoutCts.Token);
            watch.Stop();

            return new ConnectivityTcpProbeResult(
                true,
                watch.ElapsedMilliseconds,
                tcpClient.Client.RemoteEndPoint?.ToString(),
                null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            return new ConnectivityTcpProbeResult(false, watch.ElapsedMilliseconds, null, $"TCP connection timed out after {timeoutMilliseconds} ms.");
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            watch.Stop();
            return new ConnectivityTcpProbeResult(false, watch.ElapsedMilliseconds, null, ex.Message);
        }
    }

    private static async Task<ConnectivityPingProbeResult> ProbePingAsync(
        ConnectivityProbeRequest request,
        CancellationToken cancellationToken)
    {
        using var ping = new Ping();

        try
        {
            var reply = await ping.SendPingAsync(
                request.Host,
                TimeSpan.FromMilliseconds(request.TimeoutMilliseconds),
                cancellationToken: cancellationToken);

            var succeeded = reply.Status == IPStatus.Success;
            return new ConnectivityPingProbeResult(
                succeeded,
                succeeded ? reply.RoundtripTime : null,
                reply.Address?.ToString(),
                reply.Status.ToString(),
                succeeded ? null : BuildPingFailureMessage(reply.Status, request.TimeoutMilliseconds));
        }
        catch (Exception ex) when (ex is PingException or SocketException or OperationCanceledException or InvalidOperationException or PlatformNotSupportedException)
        {
            return new ConnectivityPingProbeResult(
                false,
                null,
                null,
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested ? IPStatus.TimedOut.ToString() : null,
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested
                    ? $"ICMP echo timed out after {request.TimeoutMilliseconds} ms."
                    : ex.InnerException?.Message ?? ex.Message);
        }
    }

    private static async Task<ConnectivityHttpProbeResult> ProbeHttpAsync(
        ConnectivityProbeRequest request,
        CancellationToken cancellationToken)
    {
        var requestUri = request.BuildHttpUri();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(request.TimeoutMilliseconds);

        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromMilliseconds(request.TimeoutMilliseconds),
            AllowAutoRedirect = false
        };

        var certificateRejected = false;
        if (request.ProbeKind == ConnectivityProbeKind.Https)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, errors) =>
                {
                    certificateRejected = errors != SslPolicyErrors.None && !request.AllowInvalidCertificate;
                    return !certificateRejected;
                }
            };
        }

        using var httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(request.TimeoutMilliseconds)
        };

        using var requestMessage = new HttpRequestMessage(s_httpMethod, requestUri);
        requestMessage.Headers.UserAgent.Add(s_probeUserAgent);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await httpClient.SendAsync(
                requestMessage,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            watch.Stop();

            return new ConnectivityHttpProbeResult(
                true,
                s_httpMethod.Method,
                requestUri.ToString(),
                response.StatusCode,
                response.ReasonPhrase,
                response.Headers.Server.ToString(),
                watch.ElapsedMilliseconds,
                null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            watch.Stop();
            return new ConnectivityHttpProbeResult(
                false,
                s_httpMethod.Method,
                requestUri.ToString(),
                null,
                null,
                null,
                watch.ElapsedMilliseconds,
                $"HTTP request timed out after {request.TimeoutMilliseconds} ms.");
        }
        catch (HttpRequestException ex)
        {
            watch.Stop();
            return new ConnectivityHttpProbeResult(
                false,
                s_httpMethod.Method,
                requestUri.ToString(),
                null,
                null,
                null,
                watch.ElapsedMilliseconds,
                ex.Message)
            {
                CertificateValidationFailed = certificateRejected
            };
        }
    }

    private static string BuildPingFailureMessage(IPStatus status, int timeoutMilliseconds)
    {
        return status switch
        {
            IPStatus.TimedOut => $"ICMP echo timed out after {timeoutMilliseconds} ms.",
            _ => $"Ping reply status: {status}."
        };
    }
}
