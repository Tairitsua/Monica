using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Projection;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Binding;

/// <summary>Monica sends per-definition invalidations. Other providers expose only root tokens.</summary>
internal sealed class ManagedOptionsChangeSource<T> : IOptionsChangeTokenSource<T>, IDisposable
{
    private readonly Lock _gate = new();
    private readonly IDisposable _registration;
    private ConfigurationReloadToken _token = new();

    public ManagedOptionsChangeSource(string name, IConfiguration configuration, string sectionPath,
        IConfigurationDefinitionRegistry registry, ConfigurationObjectMaterializer materializer)
    {
        Name = name;
        var definition = registry.GetAll().Single(d => d.SectionPath.Equals(sectionPath, StringComparison.OrdinalIgnoreCase));
        string Read() => materializer.ReadConfigurationJson(definition, configuration);
        var previous = Read();
        IChangeToken Observe() => configuration is IConfigurationRoot root
            ? new CompositeChangeToken(root.Providers.Select(provider => provider is MonicaConfigurationProvider managed
                ? managed.Watch(definition.DefinitionKey) : provider.GetReloadToken()).ToArray())
            : configuration.GetReloadToken();

        _registration = ChangeToken.OnChange(Observe, () =>
        {
            ConfigurationReloadToken notify;
            lock (_gate)
            {
                var next = Read();
                if (previous == next) return;
                previous = next;
                notify = Interlocked.Exchange(ref _token, new());
            }
            notify.OnReload();
        });
    }

    public string Name { get; }
    public IChangeToken GetChangeToken() => Volatile.Read(ref _token);
    public void Dispose() => _registration.Dispose();
}
