using Microsoft.AspNetCore.Authorization;
using Roles.Ordering.Reporting;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Domains.Ordering.Entities;
using Domains.Ordering.Repositories;
using Microsoft.Extensions.Http;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Authority.Authentication.Abstractions;
using System.Security.Claims;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.WebApi.ApplicationEndpoints;
using Platform.Protocol.Application;

[assembly: ApplicationHost]

internal static class OrderingHost
{
    internal const string BACKLOG = "Ordering.Query.GetOrderBacklog";
    internal const string PEER_HEADER = "X-Reporting-Peer";

    internal static async Task<WebApplication> StartAsync(string appId, Credentials credentials, int reportingPort = 0)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Application:AppId"] = appId,
            ["Application:AutonomousWork"] = "false",
            ["Deployment:Scope"] = "backlog-example"
        });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IRepositoryOrder, RepositoryOrder>();
        builder.Services.AddSingleton<IAuthorizationHandler, OrderingGrantHandler>();
        builder.Services.AddSingleton<IApplicationOperationAdmissionPolicy>(new PeerAdmission(credentials.PeerToken));
        if (appId == "orders")
        {
            builder.Services.AddSingleton<IOutboundCredentialProvider, BackgroundCredential>();
            builder.Services.AddSingleton(new ReportingPeer(new Uri($"http://127.0.0.1:{reportingPort}"), credentials.PeerToken));
        }

        builder.AddMonica(monica =>
        {
            monica.AddAuthentication(options => options.Secret = credentials.SigningKey);
            monica.AddAuthorization(auth =>
            {
                auth.AddPermissions("Ordering", PermissionScope.Application, p => p.Read(OrderingGrantHandler.ReadBacklog));
                auth.For(OrderingGrantHandler.ReadBacklog).RequireGrant();
            });
            monica.AddApplicationInvocation();
            monica.AddApplicationEndpoints();
            monica.AddEventBus().UseInProcess();
            monica.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            monica.AddApplicationModel(options => options.Applications = appId == "combined"
                ? new Dictionary<string, ApplicationPlacement>
                {
                    ["combined"] = new() { Roles = [ReferenceRoles.Ordering, ReferenceRoles.OrderingReporting] }
                }
                : new Dictionary<string, ApplicationPlacement>
                {
                    ["orders"] = new() { Roles = [ReferenceRoles.Ordering] },
                    ["reports"] = new() { Roles = [ReferenceRoles.OrderingReporting] }
                });
            if (appId == "orders")
                monica.AddApiClient().ConfigHttpClientRegisterProvider<ReportingAddress>()
                    .ConfigHttpClientBuilder(client => client.ConfigurePrimaryHttpMessageHandler(
                        () => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }));
        });

        var app = builder.Build();
        app.Urls.Add($"http://127.0.0.1:{(appId == "reports" ? reportingPort : 0)}");
        app.UseMonica();
        app.MapMonica();
        // Only the reporting process has a third draft. A local fallback would return two.
        if (appId == "reports")
            await app.Services.GetRequiredService<IRepositoryOrder>().AddAsync(
                Order.Create($"REPORT-{Environment.ProcessId}", "Reporting", 1m), CancellationToken.None);
        await app.StartAsync();
        return app;
    }

    private sealed record ReportingPeer(Uri Address, string Token);

    private sealed class ReportingAddress(ReportingPeer peer) : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId)
        {
            if (appId != "reports") throw new InvalidOperationException($"No address for {appId}.");
            options.HttpClientActions.Add(client =>
            {
                client.BaseAddress = peer.Address;
                client.DefaultRequestHeaders.Add(PEER_HEADER, peer.Token);
            });
        }
    }

    private static readonly object Worker = new();

    internal static IDisposable UseWorker(CallerPrincipalScope scope)
        => scope.Use(new ClaimsPrincipal(new ClaimsIdentity(OrderingGrantHandler.WorkerClaims(), "Worker")
        {
            BootstrapContext = Worker
        }));

    private sealed class BackgroundCredential(CallerPrincipalScope scope, IAccessTokenIssuer issuer) : IOutboundCredentialProvider
    {
        public ValueTask<AuthenticationHeaderValue?> GetCredentialAsync(CancellationToken cancellationToken = default)
        {
            var worker = scope.Current?.Identity is ClaimsIdentity identity && ReferenceEquals(identity.BootstrapContext, Worker);
            return ValueTask.FromResult<AuthenticationHeaderValue?>(worker
                ? new("Bearer", issuer.Issue(OrderingGrantHandler.WorkerClaims()).Token)
                : null);
        }
    }

    private sealed class PeerAdmission(string secret) : IApplicationOperationAdmissionPolicy
    {
        public ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
            OperationHttpBinding binding, CancellationToken cancellationToken)
        {
            if (binding != operation.InternalRpcBinding) return ValueTask.FromResult<int?>(null);
            var trusted = operation.OperationId == BACKLOG &&
                context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret),
                    Encoding.UTF8.GetBytes(context.Request.Headers[PEER_HEADER].ToString()));
            return ValueTask.FromResult<int?>(trusted ? null : StatusCodes.Status403Forbidden);
        }
    }
}
