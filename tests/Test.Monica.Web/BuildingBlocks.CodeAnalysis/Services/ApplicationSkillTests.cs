using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Generators.Operations;
using Monica.Repository.Persistence.Abstractions;
using Monica.StateStore.TaskProgress;
using Test.Monica.Generators.Operations;
using Xunit;

namespace Test.Monica.BuildingBlocks.CodeAnalysis.Services;

public sealed class ApplicationSkillTests
{
    [Fact]
    public void Generate_WhenUsingTypedTemplates_ShouldBindBothOperationsToTheOrderingRole()
    {
        var protocol = Generate([typeof(ApplicationContractAttribute).Assembly], [
            IMPLICIT_USINGS,
            """
            namespace Platform.Protocol.Application;
            public static class AppDomains { public const string Ordering = "Ordering"; }
            """,
            .. SkillExamples.Read("Contract")
        ]);
        var domain = Generate([typeof(IRepository<>).Assembly], [
            """[assembly: Monica.ApplicationModel.Annotations.ApplicationDomain("Ordering")]""",
            .. ReadDomain()
        ]);
        Assembly[] packages = [typeof(CommandHandler).Assembly, typeof(IRepository<>).Assembly];
        var role = Generate(packages, [
            IMPLICIT_USINGS,
            """
            [assembly: Monica.ApplicationModel.Annotations.ApplicationRole("ordering", "Ordering",
                Registration = typeof(Roles.Ordering.HostedServices.RoleRegistration))]
            """,
            .. SkillExamples.Read("Operation"),
            .. SkillExamples.Read("HostedService")
        ], protocol, domain);
        var host = Generate(packages,
            ["[assembly: Monica.ApplicationModel.Annotations.ApplicationHost]"], protocol, domain, role);

        var manifest = host.GeneratedSources["GeneratedApplicationManifest.g.cs"];
        Assert.Contains("""{ "Ordering.Command.ApproveOrder", "ordering" }""", manifest);
        Assert.Contains("""{ "Ordering.Query.GetOrderSummary", "ordering" }""", manifest);
        var bindings = role.GeneratedSources["ApplicationOperations.g.cs"];
        Assert.Contains("\"api/v1/ordering/orders/{id}/approve\"", bindings);
        Assert.Contains("\"api/v1/ordering/orders/{id}\"", bindings);
        CheckPermission("Commands.CommandHandlerApproveOrder", "ApproveOrderAsync", "Orders.Approve");
        CheckPermission("Queries.QueryHandlerGetOrderSummary", "GetOrderSummaryAsync", "Orders.View");

        void CheckPermission(string handler, string method, string permission)
        {
            var type = role.OutputCompilation.GetTypeByMetadataName("Roles.Ordering." + handler);
            Assert.NotNull(type);
            var action = Assert.Single(type.GetMembers(method));
            var rule = Assert.Single(action.GetAttributes(), a =>
                a.AttributeClass?.ToDisplayString() == typeof(RequirePermissionAttribute).FullName);
            Assert.Equal(permission, rule.ConstructorArguments[0].Value);
        }
    }

    [Fact]
    public async Task Process_WhenUsingHostedServiceTemplate_ShouldDrainAcceptedWorkAndSkipDuplicates()
    {
        var process = Compile<Func<CancellationToken, Task>>([
            .. ReadDomain(),
            BuildingBlockUseCaseTemplateTests.REPOSITORY_PROBE_SOURCE,
            .. SkillExamples.Read("HostedService"),
            """
            using Domains.Ordering.Entities;
            using Roles.Ordering.HostedServices;
            using TemplateVerification;
            using Xunit;

            public static class Example
            {
                public static async Task Run(CancellationToken ct)
                {
                    var buffer = new OrderApprovalBuffer();
                    var input = new OrderApprovalInput(42);
                    Assert.False(buffer.TryEnqueue(input));
                    buffer.StartAccepting();
                    Assert.True(buffer.TryEnqueue(input));
                    buffer.Complete();
                    Assert.False(buffer.TryEnqueue(input));

                    var order = new Order(42, "ORD-42");
                    var item = new OrderApprovalWorkItem(new RepositoryProbe(order));
                    Assert.True(await item.ExecuteAsync(await buffer.Reader.ReadAsync(ct), ct));
                    Assert.True(order.IsApproved);
                    Assert.False(await item.ExecuteAsync(input, ct));
                }
            }
            """
        ]);
        await process(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Authorize_WhenUsingHostPermissionExample_ShouldDistinguishReadersAndApprovers()
    {
        var rules = SkillExamples.Read("Access", "Declare and enforce a permission").Single();
        var configure = Compile<Action<WebApplicationBuilder>>(
            $$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using Monica.Core.Authorization;
            using Monica.Core.Authorization.Models;
            using Monica.Core.Modularity.Extensions;
            using Monica.Modules;

            public static class Example
            {
                public static void Run(WebApplicationBuilder builder)
                {
                    {{rules}}
                }
            }
            """);

        var builder = WebApplication.CreateBuilder();
        configure(builder);
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>();
        var reader = new ClaimsPrincipal(new ClaimsIdentity("test"));
        var approver = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Approver")], "test"));
        var ct = TestContext.Current.CancellationToken;
        Assert.False((await authorizer.AuthorizeAsync(new ClaimsPrincipal(), "Orders.View", ct: ct)).IsAllowed);
        Assert.True((await authorizer.AuthorizeAsync(reader, "Orders.View", ct: ct)).IsAllowed);
        Assert.False((await authorizer.AuthorizeAsync(reader, "Orders.Approve", ct: ct)).IsAllowed);
        Assert.True((await authorizer.AuthorizeAsync(approver, "Orders.Approve", ct: ct)).IsAllowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequireGrant_WhenUsingPublishedHandlers_ShouldReadOnlyTheConfiguredFormat(bool useBits)
    {
        var host = SkillExamples.Read("NamedGrants").Single();
        var bits = SkillExamples.Read("BitGrants").Single();
        if (useBits) host = host.Replace("IAuthorizationHandler, OrderGrantHandler", "IAuthorizationHandler, OrderBitHandler");
        var configure = Compile<Func<WebApplicationBuilder, Claim>>(host, bits,
            """
            using System.Security.Claims;
            using Microsoft.AspNetCore.Builder;

            public static class Example
            {
                public static Claim Run(WebApplicationBuilder builder)
                {
                    OrderAccess.Configure(builder);
                    return OrderBitHandler.Encode(["Orders.Approve", "Orders.Approve", "Retired"]);
                }
            }
            """);

        var builder = WebApplication.CreateBuilder();
        var encoded = configure(builder);
        Assert.Equal("001", encoded.Value);
        await using var app = builder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IPermissionAuthorizer>();
        var ct = TestContext.Current.CancellationToken;
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", "Orders.View"), encoded], "test"));
        Assert.Equal(!useBits, (await authorizer.AuthorizeAsync(caller, "Orders.View", ct: ct)).IsAllowed);
        Assert.Equal(useBits, (await authorizer.AuthorizeAsync(caller, "Orders.Approve", ct: ct)).IsAllowed);
        var old = new ClaimsPrincipal(new ClaimsIdentity([new Claim("orders.bits", "1")], "test"));
        Assert.Equal(useBits, (await authorizer.AuthorizeAsync(old, "Orders.View", ct: ct)).IsAllowed);
        Assert.False((await authorizer.AuthorizeAsync(old, "Orders.Approve", ct: ct)).IsAllowed);
    }

    [Fact]
    public async Task Export_WhenUsingCustomModule_ShouldResolveProgressAndPublishTheOutcome()
    {
        var module = SkillExamples.Read("CustomModule");
        var progress = SkillExamples.Read("Progress", "Report and finish").Single();
        var export = Compile<Func<CancellationToken, Task<ProgressSnapshot?>>>(module[0],
            $$"""
            using System.Collections.Generic;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;
            using Microsoft.Extensions.Logging;
            using Monica.Core.Modularity.Extensions;
            using Monica.StateStore.TaskProgress;
            using Platform.Infrastructure.Modules;

            public sealed class ReportExporter(ITaskProgressService progress, ILogger<ReportExporter> logger)
            {
                public async Task<Guid> ExportAsync(CancellationToken ct)
                {
                    var rows = new List<int> { 1, 2 };
                    {{progress}}
                    return run.RunId;
                }

                private static Task WriteRowsAsync(List<int> rows, IProgress<ProgressUpdate> updates, CancellationToken ct)
                    => Task.CompletedTask;
                private static Task UploadAsync(CancellationToken ct) => Task.CompletedTask;
            }

            public static class Example
            {
                public static async Task<ProgressSnapshot?> Run(CancellationToken ct)
                {
                    var builder = Host.CreateApplicationBuilder();
                    {{module[1]}}
                    using var host = builder.Build();
                    await host.StartAsync(ct);
                    await using var scope = host.Services.CreateAsyncScope();
                    var id = await scope.ServiceProvider.GetRequiredService<ReportExporter>().ExportAsync(ct);
                    var snapshot = await scope.ServiceProvider.GetRequiredService<ITaskProgressService>().GetAsync(id, ct);
                    await host.StopAsync(ct);
                    return snapshot;
                }
            }
            """);

        var snapshot = await export(TestContext.Current.CancellationToken);
        Assert.NotNull(snapshot);
        Assert.Equal(ProgressOutcome.Succeeded, snapshot.Outcome);
        Assert.Equal(new ProgressUpdate(2, 2, "Uploading"), snapshot.Update);
    }

    private static string[] ReadDomain() => [
        .. SkillExamples.Read("ConnectedUseCase", "Entity"),
        .. SkillExamples.Read("ConnectedUseCase", "Repository and Projection"),
        .. SkillExamples.Read("ConnectedUseCase", "Context")
    ];

    private const string IMPLICIT_USINGS = """
        global using System;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static GeneratorTestHarness.GeneratorTestRun Generate(
        Assembly[] packages, string[] sources, params GeneratorTestHarness.GeneratorTestRun[] dependencies)
    {
        var run = GeneratorTestHarness.RunWithReferences(
            sources.Select(s => s.Replace("$RequirementId$", "ORD-REQ-001", StringComparison.Ordinal)).ToArray(),
            packages, dependencies.Select(d => d.OutputCompilation.ToMetadataReference()),
            new OperationSourceGenerator());
        Check(run.DriverDiagnostics);
        Check(run.OutputCompilation.GetDiagnostics(TestContext.Current.CancellationToken));
        return run;
    }

    private static T Compile<T>(params string[] sources) where T : Delegate
    {
        var run = GeneratorTestHarness.Run([IMPLICIT_USINGS, .. sources]);
        using var stream = new MemoryStream();
        var emitted = run.OutputCompilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Check(emitted.Diagnostics);
        return Assembly.Load(stream.ToArray()).GetType("Example", throwOnError: true)!
            .GetMethod("Run")!.CreateDelegate<T>();
    }

    private static void Check(IEnumerable<Diagnostic> diagnostics) =>
        Assert.DoesNotContain(diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
}
