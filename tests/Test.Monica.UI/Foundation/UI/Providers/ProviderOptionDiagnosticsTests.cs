using Test.Monica.UI.Shell.Support;
using System.Collections.Immutable;
using System.Globalization;
using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.UI.Localization;
using Monica.StateStore.UI.Models;
using Monica.StateStore.UI.Components;
using Monica.StateStore.UI.Support;
using Monica.Testing.Localization;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Diagnostics;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.UI.Providers;

public sealed class ProviderOptionDiagnosticsTests
{
    [Fact]
    public async Task StateStore_options_WhenDiagnosticsTargetIsAbsent_ShouldSkipAuthorization()
    {
        var authorization = new CountingAuthorizationService();
        await using var context = CreateContextWithPolicy(authorization);
        var provider = new StateStoreProviderInfo
        {
            ProviderType = EStateStoreProviderType.Memory,
            ImplementationType = "MemoryCacheProvider"
        };

        var surface = context.Render<StateStoreProviderOptions>(parameters => parameters
            .Add(component => component.Provider, provider));

        authorization.CallCount.Should().Be(0);
        surface.Markup.Should().Contain("ProviderDetail:Messages:ConfigurationShared");
    }

    [Fact]
    public async Task StateStore_options_WhenAccessIsDenied_ShouldNotReachFacadeResolution()
    {
        await using var context = CreateContext(allow: false);
        var surface = context.Render<StateStoreProviderOptions>(parameters => parameters
            .Add(component => component.Provider, CreateStateStoreProvider()));

        surface.WaitForAssertion(() =>
        {
            surface.Markup.Should().Contain("ProviderDetail:Messages:ConfigurationAccessDenied");
            surface.Markup.Should().NotContain("ProviderDetail:Messages:ConfigurationLoadFailed");
        });
    }

    [Fact]
    public async Task StateStore_evidence_ShouldAuthorizeOnlyWhenOpeningOptionsAndReauthorizeOnReturn()
    {
        var authorization = new CountingAuthorizationService();
        await using var context = CreateContextWithPolicy(authorization);
        var provider = CreateStateStoreProvider();
        var surface = context.Render<StateStoreProviderEvidence>(parameters => parameters
            .Add(component => component.Inventory, new StateStoreInventory([provider]))
            .Add(component => component.Identity, provider.UniqueId));

        authorization.CallCount.Should().Be(0);
        surface.Render(parameters => parameters.Add(component => component.Tab, "options"));
        surface.WaitForAssertion(() =>
        {
            authorization.CallCount.Should().Be(1);
            surface.Markup.Should().Contain("ProviderDetail:Messages:ConfigurationLoadFailed");
        });

        surface.Render(parameters => parameters.Add(component => component.Tab, "capabilities"));
        surface.WaitForAssertion(() => surface.FindComponents<StateStoreProviderOptions>().Should().BeEmpty());
        surface.Render(parameters => parameters.Add(component => component.Tab, "options"));

        surface.WaitForAssertion(() => authorization.CallCount.Should().Be(2));
    }

    [Fact]
    public async Task Option_diagnostics_panel_WhenRedactedOrRevealed_ShouldRenderTheMatchingSecurityState()
    {
        await using var context = CreateContext();
        var moduleKey = ModuleKey.FromModuleType(typeof(ModuleStateStore));
        var redacted = CreateDiagnostics(
            moduleKey,
            ModuleOptionDiagnosticsExposureMode.Redacted,
            ModuleOptionDiagnosticValueKind.Presence,
            value: null);
        var revealed = CreateDiagnostics(
            moduleKey,
            ModuleOptionDiagnosticsExposureMode.RevealSensitive,
            ModuleOptionDiagnosticValueKind.Value,
            value: "local-debug-secret");

        var protectedPanel = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, redacted));
        protectedPanel.Markup.Should().Contain("ModuleDrawer:Options:Present");
        protectedPanel.Markup.Should().NotContain("local-debug-secret");

        var revealedPanel = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, revealed));
        revealedPanel.Markup.Should().Contain("ModuleDrawer:Options:RevealPolicyTitle");
        revealedPanel.Markup.Should().Contain("local-debug-secret");
    }

    [Fact]
    public void StateStore_provider_labels_WhenCultureChanges_ShouldComeFromTheUILocalizer()
    {
        var provider = new StateStoreProviderInfo { ProviderType = EStateStoreProviderType.Memory };
        IStringLocalizer english = new DictionaryStringLocalizer(new Dictionary<string, string>
        {
            ["KeyExplorer:Labels:DefaultProvider"] = "Default",
            ["ProviderDetail:ProviderTypes:Memory"] = "In-memory"
        });
        IStringLocalizer chinese = new DictionaryStringLocalizer(new Dictionary<string, string>
        {
            ["KeyExplorer:Labels:DefaultProvider"] = "默认",
            ["ProviderDetail:ProviderTypes:Memory"] = "内存缓存"
        });

        english.GetProviderDisplayName(provider).Should().Be("Default");
        english.GetProviderTypeText(provider.ProviderType).Should().Be("In-memory");
        chinese.GetProviderDisplayName(provider).Should().Be("默认");
        chinese.GetProviderTypeText(provider.ProviderType).Should().Be("内存缓存");
    }

    private static StateStoreProviderInfo CreateStateStoreProvider() => new()
    {
        ProviderType = EStateStoreProviderType.Redis,
        IsDistributed = true,
        ImplementationType = "RedisStateStore",
        OptionDiagnosticsTarget = new ModuleOptionDiagnosticsTarget(
            ModuleKey.FromModuleType(typeof(ModuleStateStore)),
            ModuleOptionProfileSelector.Default)
    };

    private static ModuleOptionDiagnostics CreateDiagnostics(
        ModuleKey moduleKey,
        ModuleOptionDiagnosticsExposureMode exposureMode,
        ModuleOptionDiagnosticValueKind kind,
        string? value)
    {
        return new ModuleOptionDiagnostics
        {
            ModuleKey = moduleKey,
            OptionTypeName = "SampleProviderOptions",
            ExposureMode = exposureMode,
            IsFinalized = true,
            SensitiveEntryCount = 1,
            ContainsRevealedSensitiveValues = exposureMode == ModuleOptionDiagnosticsExposureMode.RevealSensitive,
            Entries = ImmutableArray.Create(new ModuleOptionDiagnosticEntry
            {
                Name = "ApiKey",
                Path = "ApiKey",
                TypeName = "System.String",
                Kind = kind,
                Value = value,
                IsPresent = kind == ModuleOptionDiagnosticValueKind.Presence,
                IsSensitive = true
            })
        };
    }

    private static BunitContext CreateContext(bool allow = true)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./_content/Monica.UI.Primitives/modal.js").Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./_content/Monica.UI.Primitives/tabs.js").Mode = JSRuntimeMode.Loose;
        context.Services.AddScoped<MoDialogs>();
        context.Services.AddScoped<MoNotifications>();
        context.Services.AddSingleton(TestPagePermissions.Create(allow));
        context.Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        context.Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        context.Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        context.Services.AddSingleton<IStringLocalizer<StateStoreResource>, EchoStringLocalizer<StateStoreResource>>();
        context.Services.AddSingleton<IStringLocalizer<SharedResource>, EchoStringLocalizer<SharedResource>>();
        return context;
    }

    private static BunitContext CreateContextWithPolicy(CountingAuthorizationService authorization)
    {
        var context = CreateContext(allow: false);
        context.Services.AddSingleton(TestPagePermissions.Create((_, _) =>
        {
            authorization.CallCount++;
            return Task.FromResult(true);
        }));
        return context;
    }

    private sealed class CountingAuthorizationService
    {
        public int CallCount { get; set; }
    }

    private sealed class DictionaryStringLocalizer(IReadOnlyDictionary<string, string> values) : IStringLocalizer
    {
        public LocalizedString this[string name] => new(
            name,
            values.TryGetValue(name, out var value) ? value : name,
            !values.ContainsKey(name));

        public LocalizedString this[string name, params object[] arguments]
        {
            get
            {
                var template = values.TryGetValue(name, out var value) ? value : name;
                return new LocalizedString(
                    name,
                    string.Format(CultureInfo.InvariantCulture, template, arguments),
                    !values.ContainsKey(name));
            }
        }

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) =>
            values.Select(pair => new LocalizedString(pair.Key, pair.Value, false));

        public IStringLocalizer WithCulture(CultureInfo culture) => this;
    }
}
