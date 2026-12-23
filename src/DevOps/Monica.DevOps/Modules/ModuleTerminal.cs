using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.Localization;
using Monica.DevOps.Terminal.Facades;
using Monica.DevOps.Terminal.Services;
using Monica.DevOps.Terminal.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the local terminal module.
/// </summary>
public static class ModuleTerminalBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the local terminal module and applies optional configuration.
        /// </summary>
        /// <param name="action">Optional module option configuration delegate.</param>
        /// <returns>The terminal module registration.</returns>
        public ModuleRegistration<ModuleTerminal, ModuleTerminalOption> AddTerminal(Action<ModuleTerminalOption>? action = null)
        {
            return builder.AddModule<ModuleTerminal, ModuleTerminalOption>(action);
        }
    }
}

/// <summary>
/// Local process-backed terminal module.
/// </summary>
/// <remarks>Sessions and commands are host-owned in memory. UI departure does not cancel execution;
/// host async disposal requests cancellation and joins process/output/callback drainage.
/// Owner partition keys do not provide authentication or authorization.</remarks>
public sealed class ModuleTerminal : MonicaModule<ModuleTerminalOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(TerminalPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Execute(TerminalPermissions.Execute, PermissionTraits.Sensitive | PermissionTraits.Destructive | PermissionTraits.HostControl);
            }, typeof(ModuleTerminal)));
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<TerminalResource>());
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleTerminalOption> context)
    {
        var services = context.Services;
        services.AddSingleton<TerminalEnvironmentDetector>();
        services.AddSingleton<TerminalCommandRunner>();
        services.AddSingleton<TerminalSessionService>();
        services.AddScoped<TerminalFacade>();
    }
}

/// <summary>
/// Configuration options for the local terminal module.
/// </summary>
public sealed class ModuleTerminalOption : ModuleOptions<ModuleTerminal>
{
    /// <summary>
    /// Gets or sets the default command timeout in seconds. UI calls use this value when no override is supplied.
    /// </summary>
    public int DefaultTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Gets or sets the maximum timeout in seconds accepted by the command runner.
    /// </summary>
    public int MaxTimeoutSeconds { get; set; } = 900;

    /// <summary>
    /// Gets or sets the maximum number of lines retained in each command result and session transcript.
    /// Defaults to 2,000 including a truncation notice. Zero retains no lines. Each tail also holds at most
    /// 4 MiB of UTF-16 payload, excluding the notice. This does not limit delivery to live observers.
    /// </summary>
    public int MaxOutputLines { get; set; } = 2_000;

    /// <summary>
    /// Gets or sets the maximum number of history entries retained per terminal session.
    /// </summary>
    public int MaxHistoryEntries { get; set; } = 100;
}
