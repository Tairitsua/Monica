using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;
using ApplicationModel.Domain;
using ApplicationModel.Role;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.Results;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.ApplicationModel;

public sealed class SelectiveApplicationModelTests
{
    [Fact]
    public async Task Compose_WhenCatalogContainsRemoteImplementations_ShouldLoadOnlyDeclaredLocalBindings()
    {
        await using var app = await new SelectiveFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var model = app.Services.GetRequiredService<IApplicationModel>();

        Assert.True(model.Domains.ContainsKey("Vision"));
        Assert.Equal("ocr", model.ResolveRoleAppId("vision.ocr"));
        Assert.False(model.IsRoleAvailable("vision.ocr"));
        Assert.False(model.IsRoleActive("vision.ocr"));
        Assert.True(model.IsRoleAvailable("ordering.worker"));
        Assert.False(model.IsRoleActive("ordering.worker"));
        Assert.Null(model.GetOperation("Vision.IContractExternal.ReadAsync").Binding);
        Assert.Equal("OperationApi", model.GetOperation("Ordering.IContractApi.ReadAsync").Binding!.ImplementationType.Name);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name == "ApplicationModel.UnavailableRole");

        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        Assert.Equal("ordinary", (await scope.Resolve<IContractWorker>().OrdinaryAsync(new(), scope.CancellationToken)).Data);
        var result = await scope.Resolve<IContractExternal>().ReadAsync(new(), scope.CancellationToken);
        Assert.False(result.IsSuccess());
    }

    [Fact]
    public async Task Compose_WhenAnOmittedRoleIsAssignedHere_ShouldFailBeforeStarting()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            new SelectiveFactory("ocr").CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("Active role 'vision.ocr' has no implementation", error.ToString());
    }

    [Fact]
    public async Task Compose_WhenLocalInventoryHidesADiscoveredRole_ShouldRejectTheInconsistentManifest()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new SelectiveFactory(manifestType: typeof(InconsistentSelectiveManifest))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("absent from the local compiled manifest", error.ToString());
    }

    [Fact]
    public async Task Compose_WhenAnotherModuleAddsACompetingContract_ShouldRejectItBeforeActivation()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            new SelectiveFactory(competingClient: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("must have exactly one generated client", error.ToString());
    }

    private sealed class SelectiveFactory(string appId = "api", Type? manifestType = null, bool competingClient = false)
        : MonicaTestApplicationFactory<ApiQuery>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApiQuery).Assembly, typeof(DomainDeclaration).Assembly, typeof(Worker).Assembly];

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.RemoveAll<IHttpClientFactory>();
            services.AddHttpClient();
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.AppId = appId);
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = manifestType ?? typeof(SelectiveManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["api"] = new() { Roles = ["ordering.api"] },
                    ["worker"] = new() { Roles = ["ordering.worker"] },
                    ["ocr"] = new() { Roles = ["vision.ocr"] }
                };
            });
            builder.AddTestRouting();
            if (competingClient)
                builder.AddApplication().ConfigureServices(context =>
                    context.Services.AddScoped<IContractApi>(_ => throw new InvalidOperationException("Should not activate.")));
            builder.AddDependencyInjection();
        }
    }
}
