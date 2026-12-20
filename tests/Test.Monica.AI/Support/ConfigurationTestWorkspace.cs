using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.AI.Configuration.Models;
using Monica.AI.Configuration.Services;
using Monica.AI.Providers.Anthropic;
using Monica.AI.Providers.OpenAI;
using Monica.AI.Services;
using Monica.Configuration.Bootstrap;
using Monica.Core.Configuration;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using NSubstitute;

namespace Test.Monica.AI.Support;

/// <summary>Uses the real scoped editor and monitor for persistence scenarios. Pure provider tests need no host.</summary>
internal sealed class ConfigurationTestWorkspace : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("monica-ai-configuration-");
    private readonly IDataProtectionProvider _keys;
    private IHost? _host;
    private IServiceScope? _scope;
    private OptionsRevision? _initial;
    public string RootPath => _directory.FullName;
    public AIModelCatalog Catalog { get; } = new();
    public IServiceProvider Services => _scope!.ServiceProvider;
    public IOptionsEditor<OptionsAIProviders> Editor => Services.GetRequiredService<IOptionsEditor<OptionsAIProviders>>();
    public OptionsRevision Revision(int writes) => _initial! with { Version = _initial.Version + writes };
    public OptionsAIProviders Active => Services.GetRequiredService<IOptionsMonitor<OptionsAIProviders>>().CurrentValue;

    public ConfigurationTestWorkspace()
    {
        Catalog.AddReservedModels(OpenAIReservedModels.Models);
        Catalog.AddReservedModels(AnthropicReservedModels.Models);
        _keys = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(RootPath, "test-key-ring")));
    }

    public static async Task<ConfigurationTestWorkspace> OpenAsync()
    {
        var workspace = new ConfigurationTestWorkspace();
        try { await workspace.RestartAsync(); return workspace; }
        catch { workspace.Dispose(); throw; }
    }

    public async Task RestartAsync()
    {
        _scope?.Dispose();
        _host?.Dispose();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = RootPath });
        builder.Services.AddSingleton(_keys);
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault().Add(typeof(OptionsAIProviders).Assembly));
            monica.AddAuthorization(auth => auth.ForOperational().AllowAnonymous());
            monica.AddAI(options => options.EnableProviderEditing = true);
            monica.AddConfiguration(MonicaConfigurationInputPlan.Create(plan =>
                plan.UseFileConfigurationStore(options => options.RootDirectory = RootPath)));
        });
        _host = builder.Build();
        await _host.StartAsync(TestContext.Current.CancellationToken);
        _scope = _host.Services.CreateScope();
        _initial = (await Editor.ReadAsync(TestContext.Current.CancellationToken)).Revision;
    }

    public AIConfigurationService CreateService(params AIProviderDefinition[] definitions) =>
        CreateService(new ModuleAIOption(), definitions);

    public AIConfigurationService CreateService(ModuleAIOption options, params AIProviderDefinition[] definitions)
    {
        options.EnableProviderEditing = _host is not null;
        return new(_host is not null ? Services.GetRequiredService<IOptionsMonitor<OptionsAIProviders>>()
            : Substitute.For<IOptionsMonitor<OptionsAIProviders>>(), definitions, Catalog, _keys, Options.Create(options));
    }

    public void Dispose()
    {
        _scope?.Dispose();
        _host?.Dispose();
        _directory.Delete(recursive: true);
    }
}
