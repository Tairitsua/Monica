using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Core.UI.Localization;
using Monica.Core.UI.Pages;
using Monica.UI.Shell.Support;
using Monica.Core.UI.UIModuleSystem.Components;
using Monica.UI.Shared.Components.Diagnostics;
using Monica.Core.UI.UIModuleSystem.State;
using Monica.Core.UI.UIModuleSystem.Support;
using MudBlazor;
using Test.Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.UIModuleSystem;

public sealed class ModuleSystemWorkbenchComponentTests
{
    [Theory]
    [InlineData("en-US", "Declare service contracts")]
    [InlineData("zh-CN", "声明服务契约")]
    public void DeclareContracts_phase_uses_the_real_bilingual_resource(
        string cultureName,
        string expectedLabel)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddLocalization().AddResource<ModuleSystemResource>();
        });
        using var localizationHost = builder.Build();
        var localizer = localizationHost.Services
            .GetRequiredService<IStringLocalizer<ModuleSystemResource>>();
        using var culture = new CultureScope(cultureName);

        ModuleDiagnosticsDisplay.Phase(ModulePhase.DeclareContracts, localizer)
            .Should().Be(expectedLabel);
    }

    [Fact]
    public async Task Unauthorized_page_never_invokes_the_diagnostics_boundary()
    {
        var facadeCalls = 0;
        await using var context = new ModuleSystemWorkbenchUiTestContext(configureServices: services =>
        {
            AddOperationalAccess(services, Environments.Production);
            services.AddSingleton(new ModuleSystemWorkbenchSessionFactory(
                ModuleSystemWorkbenchTestData.Calls(snapshot: () =>
                {
                    facadeCalls++;
                    return Result.Success(ModuleSystemWorkbenchTestData.Snapshot());
                })));
        });

        var cut = context.Render<ModuleSystemPage>();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Access:DeniedTitle"));
        facadeCalls.Should().Be(0);
    }

    [Fact]
    public async Task Module_query_exists_only_while_the_explicit_module_drawer_is_open()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext(configureServices: services =>
        {
            AddOperationalAccess(services, Environments.Development);
            services.AddSingleton(new ModuleSystemWorkbenchSessionFactory(
                ModuleSystemWorkbenchTestData.Calls()));
        });

        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(
            $"/module-system-dashboard/modules?module={Uri.EscapeDataString(ModuleSystemWorkbenchTestData.BetaKey.Id)}");
        var cut = context.Render<ModuleSystemPage>(parameters => parameters
            .Add(component => component.Section, "modules"));
        cut.WaitForAssertion(() => cut.FindComponent<ModuleWorkbenchModuleDrawer>()
            .Instance.Session.IsModuleDrawerOpen.Should().BeTrue());
        var session = cut.FindComponent<ModuleWorkbenchModuleDrawer>().Instance.Session;
        await context.DialogProvider.WaitForElement("button[aria-label='Aria:CloseModuleDrawer']").ClickAsync();

        cut.WaitForAssertion(() =>
        {
            session.IsModuleDrawerOpen.Should().BeFalse();
            new Uri(navigation.Uri).PathAndQuery.Should().Be("/module-system-dashboard/modules");
        });

        var performance = cut.FindAll("a")
            .Single(link => link.GetAttribute("href")!.EndsWith("/performance", StringComparison.Ordinal));
        new Uri(performance.GetAttribute("href")!).PathAndQuery.Should().Be("/module-system-dashboard/performance");
    }

    [Fact]
    public async Task Root_route_keeps_the_automatic_workbench_selection_internal_and_the_url_clean()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext(configureServices: services =>
        {
            AddOperationalAccess(services, Environments.Development);
            services.AddSingleton(new ModuleSystemWorkbenchSessionFactory(
                ModuleSystemWorkbenchTestData.Calls()));
        });

        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/module-system-dashboard");
        var cut = context.Render<ModuleSystemPage>();

        cut.WaitForAssertion(() =>
        {
            var drawer = cut.FindComponent<ModuleWorkbenchModuleDrawer>();
            drawer.Instance.Session.SelectedModule.Should().NotBeNull();
            drawer.Instance.Session.IsModuleDrawerOpen.Should().BeFalse();
            new Uri(navigation.Uri).PathAndQuery.Should().Be("/module-system-dashboard");
        });
    }

    [Fact]
    public async Task Initial_and_failed_states_have_distinct_observable_ui()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var initial = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        var loading = context.Render<ModuleWorkbenchLoadState>(parameters => parameters
            .Add(component => component.Session, initial));
        loading.Markup.Should().Contain("Load:Loading");

        await using var failed = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        var request = failed.BeginSnapshotRequest(isInitial: true);
        failed.CompleteSnapshotRequest(request, Result.Failure<ModuleDiagnosticsSnapshot>("offline"));
        var error = context.Render<ModuleWorkbenchLoadState>(parameters => parameters
            .Add(component => component.Session, failed));

        error.Markup.Should().Contain("Load:FailedTitle");
        error.Markup.Should().Contain("Actions:Retry");
    }

    [Fact]
    public async Task Refresh_failure_remains_visible_above_every_workbench_section()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();
        var request = session.BeginSnapshotRequest(isInitial: false);
        session.CompleteSnapshotRequest(request, Result.Failure<ModuleDiagnosticsSnapshot>("offline"));

        var cut = context.Render<ModuleWorkbenchNotices>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/performance")));

        cut.Markup.Should().Contain("Workbench:Stale:Title");
        cut.Markup.Should().Contain("Actions:Retry");
    }

    [Fact]
    public async Task Module_catalog_filters_records_from_the_URL()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();
        var cut = context.Render<ModuleWorkbenchModules>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/modules?q=Beta&state=active&cap=web")));

        cut.Find(".ms-mod-table").TextContent.Should().Contain("BetaModule");
        cut.Find(".ms-mod-table").TextContent.Should().NotContain("AlphaModule");
    }

    [Fact]
    public async Task Module_catalog_opens_full_identity_without_copying_from_the_row()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();

        var cut = context.Render<ModuleWorkbenchModules>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/modules")));

        var link = cut.FindAll(".ms-mod-table a.ms-row-link").Single(anchor => anchor.TextContent == "BetaModule");
        Uri.UnescapeDataString(link.GetAttribute("href")!).Should().Contain(ModuleSystemWorkbenchTestData.BetaKey.Id);
        cut.FindAll(".ms-mod-table .mo-copy-button").Should().BeEmpty();
    }

    [Fact]
    public async Task Discovery_loads_the_assembly_explorer_and_defaults_to_attention_when_issues_exist()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var inventoryCalls = 0;
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls(
            inventory: () =>
            {
                inventoryCalls++;
                return Result.Success(ModuleSystemWorkbenchTestData.Inventory());
            }));
        await session.InitializeAsync();

        await session.EnsureAssemblyInventoryLoadedAsync();
        var cut = context.Render<ModuleWorkbenchDiscovery>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/discovery")));
        cut.WaitForAssertion(() =>
        {
            session.AssemblyInventoryState.Should().Be(ModuleSystemLazyLoadState.Ready);
            session.AssemblyFacet.Should().Be(AssemblyInventoryFacet.Attention);
            cut.Markup.Should().Contain("Failed.Assembly");
            cut.FindAll(".ms-asm-card").Should().ContainSingle();
            cut.Find(".ms-asm-card").TextContent.Should().NotContain("Scanned.Assembly");
            cut.Markup.Should().Contain("Test.*");

        });

        inventoryCalls.Should().Be(1);
        session.FilteredAssemblies.Should().ContainSingle(record =>
            record.Outcome == TypeDiscoveryAssemblyOutcome.ResolutionFailed);
    }

    [Fact]
    public async Task Selected_module_drawer_renders_the_synchronized_selection()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();
        session.SelectModule(session.Snapshot!.Modules[1]);

        var cut = context.Render<ModuleWorkbenchModuleDrawer>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, $"?module={Uri.EscapeDataString(ModuleSystemWorkbenchTestData.BetaKey.Id)}")));

        context.DialogProvider.WaitForAssertion(() =>
            context.DialogProvider.Find("[role='dialog'] h2").TextContent.Should().Be("BetaModule"));
        session.SelectedModule!.ModuleKey.Should().Be(ModuleSystemWorkbenchTestData.BetaKey);
        session.IsModuleDrawerOpen.Should().BeTrue();
    }

    [Fact]
    public async Task Configuration_projection_renders_nested_redacted_values_without_copy_affordances()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(ModuleSystemWorkbenchTestData.AlphaKey);

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        cut.Markup.Should().Contain("ModuleDrawer:Options:RedactedPolicyTitle");
        cut.Markup.Should().Contain("Transport");
        cut.Markup.Should().Contain("RetryDelays");
        cut.Markup.Should().Contain("ApiToken");
        cut.Markup.Should().Contain("ModuleDrawer:Options:SensitiveProtected");
        cut.Markup.Should().NotContain("ModuleDrawer:Options:ExcludedCount");
        cut.Markup.Should().NotContain("debug-secret-value");
        cut.FindAll("button").Should().BeEmpty();
    }

    [Fact]
    public async Task Configuration_projection_in_sensitive_debug_mode_renders_a_strong_warning_and_revealed_value()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(
            ModuleSystemWorkbenchTestData.AlphaKey,
            ModuleOptionDiagnosticsExposureMode.RevealSensitive);

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        cut.Markup.Should().Contain("ModuleDrawer:Options:RevealPolicyTitle");
        cut.Markup.Should().Contain("ModuleDrawer:Options:SensitiveRevealed");
        cut.Markup.Should().Contain("debug-secret-value");
        cut.Find(".option-entry--revealed-sensitive").Should().NotBeNull();
    }

    [Fact]
    public async Task Configuration_projection_in_sensitive_debug_mode_does_not_mark_an_empty_secret_as_visible()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(
            ModuleSystemWorkbenchTestData.AlphaKey,
            ModuleOptionDiagnosticsExposureMode.RevealSensitive) with
        {
            ContainsRevealedSensitiveValues = false,
            Entries =
            [
                new ModuleOptionDiagnosticEntry
                {
                    Name = "ApiToken",
                    Path = "ApiToken",
                    TypeName = "System.String",
                    Kind = ModuleOptionDiagnosticValueKind.Value,
                    Value = string.Empty,
                    IsSensitive = true
                }
            ]
        };

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        cut.FindAll(".option-entry--revealed-sensitive").Should().BeEmpty();
        cut.Markup.Should().Contain("ModuleDrawer:Options:SensitiveProtected");
    }

    [Fact]
    public async Task Configuration_projection_in_sensitive_debug_mode_marks_nested_groups_as_visible()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(
            ModuleSystemWorkbenchTestData.AlphaKey,
            ModuleOptionDiagnosticsExposureMode.RevealSensitive) with
        {
            Entries =
            [
                new ModuleOptionDiagnosticEntry
                {
                    Name = "ApiTokens",
                    Path = "ApiTokens",
                    TypeName = "List<ApiTokenOptions>",
                    Kind = ModuleOptionDiagnosticValueKind.Collection,
                    IsSensitive = true,
                    Count = 1,
                    Children =
                    [
                        new ModuleOptionDiagnosticEntry
                        {
                            Name = "[0]",
                            Path = "ApiTokens[0]",
                            TypeName = "ApiTokenOptions",
                            Kind = ModuleOptionDiagnosticValueKind.Object,
                            IsSensitive = true,
                            Children =
                            [
                                new ModuleOptionDiagnosticEntry
                                {
                                    Name = "Value",
                                    Path = "ApiTokens[0].Value",
                                    TypeName = "String",
                                    Kind = ModuleOptionDiagnosticValueKind.Value,
                                    Value = "nested-debug-secret",
                                    IsSensitive = true
                                }
                            ]
                        }
                    ]
                }
            ]
        };

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        var groups = cut.FindAll("details.option-entry--revealed-sensitive");
        groups.Should().HaveCount(2);
        foreach (var group in groups)
        {
            group.QuerySelector(":scope > summary")!.TextContent
                .Should().Contain("ModuleDrawer:Options:SensitiveRevealed")
                .And.NotContain("ModuleDrawer:Options:SensitiveProtected");
            group.QuerySelector(":scope > summary .mud-chip")!.ClassList
                .Should().Contain("mud-chip-color-error");
        }

        cut.Markup.Should().Contain("nested-debug-secret");
    }

    [Fact]
    public async Task Configuration_projection_WhenTheGlobalBoundIsReached_ShouldShowTheTruncationState()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(ModuleSystemWorkbenchTestData.AlphaKey) with
        {
            IsTruncated = true
        };

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        cut.Markup.Should().Contain("ModuleDrawer:Options:ProjectionTruncated");
    }

    [Fact]
    public async Task Configuration_projection_WhenAGroupIsBounded_ShouldMarkTheEntryAsPartial()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var diagnostics = ModuleSystemWorkbenchTestData.Options(ModuleSystemWorkbenchTestData.AlphaKey) with
        {
            Entries =
            [
                new ModuleOptionDiagnosticEntry
                {
                    Name = "NestedOptions",
                    Path = "NestedOptions",
                    TypeName = "NestedOptions",
                    Kind = ModuleOptionDiagnosticValueKind.Object,
                    IsTruncated = true
                }
            ]
        };

        var cut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, diagnostics));

        cut.Markup.Should().Contain("ModuleDrawer:Options:EntryTruncated");
    }

    [Fact]
    public async Task Configuration_projection_distinguishes_unfinalized_from_empty_configuration()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var unfinalized = ModuleSystemWorkbenchTestData.Options(ModuleSystemWorkbenchTestData.AlphaKey) with
        {
            IsFinalized = false,
            Entries = []
        };
        var empty = unfinalized with { IsFinalized = true };

        var pendingCut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, unfinalized));
        pendingCut.Markup.Should().Contain("ModuleDrawer:Options:UnfinalizedTitle");
        pendingCut.Markup.Should().NotContain("ModuleDrawer:Options:EmptyTitle");

        var emptyCut = context.Render<ModuleOptionDiagnosticsPanel>(parameters => parameters
            .Add(component => component.Diagnostics, empty));
        emptyCut.Markup.Should().Contain("ModuleDrawer:Options:EmptyTitle");
        emptyCut.Markup.Should().NotContain("ModuleDrawer:Options:UnfinalizedTitle");
    }

    [Theory]
    [InlineData("en-US", "Recorded 12.0 ms; configured budget 8.00 ms.")]
    [InlineData("zh-CN", "记录 12.0 ms，配置预算 8.00 ms。")]
    public async Task Structured_finding_code_is_rendered_from_the_real_bilingual_resources(
        string cultureName,
        string expectedMessage)
    {
        var finding = new ModuleDiagnosticFinding
        {
            Code = ModuleDiagnosticFindingCodes.PERFORMANCE_BUDGET_EXCEEDED,
            Severity = ModuleDiagnosticFindingSeverity.Warning,
            Evidence = new ModuleDiagnosticFindingEvidence
            {
                Kind = ModuleDiagnosticFindingEvidenceKind.PerformanceBudget,
                PerformanceMetric = ModulePerformanceBudgetKind.TypeDiscovery,
                ActualDurationMs = 12,
                LimitDurationMs = 8
            }
        };
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddLocalization().AddResource<ModuleSystemResource>();
        });
        using var localizationHost = builder.Build();
        var localizer = localizationHost.Services
            .GetRequiredService<IStringLocalizer<ModuleSystemResource>>();
        using var culture = new CultureScope(cultureName);
        await using var context = new ModuleSystemWorkbenchUiTestContext(localizer);
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls(
            snapshot: () => Result.Success(ModuleSystemWorkbenchTestData.Snapshot(findings: [finding]))));
        await session.InitializeAsync();

        var cut = context.Render<ModuleWorkbenchOverview>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context)));

        cut.Find("#module-findings").TextContent.Should().Contain(expectedMessage);
        cut.Markup.Should().NotContain("Findings:PerformanceBudgetExceeded");
    }

    [Fact]
    public async Task Overview_WithoutStartupMarker_ShouldUseCompositionSpectrumWithUntrackedNote()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var snapshot = ModuleSystemWorkbenchTestData.Snapshot(applicationStartupDurationMs: null);
        await using var session = new ModuleSystemWorkbenchSession(
            ModuleSystemWorkbenchTestData.Calls(snapshot: () => Result.Success(snapshot)));
        await session.InitializeAsync();

        var cut = context.Render<ModuleWorkbenchOverview>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context)));

        cut.Find(".ms-untracked-note").TextContent.Should().Contain("Workbench:Overview:Untracked");
        cut.Find(".ms-decision .ms-display-label").TextContent.Should().Contain("Workbench:Overview:Composition");
        cut.Find(".ms-decision .mo-vl-display__value").TextContent.Trim().Should().Be("24.0");
        cut.Find(".ms-decision .mo-vl-display__unit").TextContent.Trim().Should().Be("ms");
    }

    [Fact]
    public async Task Performance_WithTrackedBaseline_ShouldRenderExactApplicationStartupDelta()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();
        await ImportBaselineAsync(session, ModuleSystemWorkbenchTestData.Export(applicationStartupDurationMs: 30));

        var cut = context.Render<ModuleWorkbenchPerformance>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/performance")));

        cut.Find(".ms-baseline-stats dd[title]").GetAttribute("title").Should().Be("6.1250 ms");
    }

    [Theory]
    [InlineData(null, 30d)]
    [InlineData(36.125d, null)]
    public async Task Performance_WhenEitherSnapshotIsUntracked_ShouldMarkApplicationStartupDeltaUnavailable(
        double? currentStartupDurationMs,
        double? baselineStartupDurationMs)
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        var snapshot = ModuleSystemWorkbenchTestData.Snapshot(
            applicationStartupDurationMs: currentStartupDurationMs);
        await using var session = new ModuleSystemWorkbenchSession(
            ModuleSystemWorkbenchTestData.Calls(snapshot: () => Result.Success(snapshot)));
        await session.InitializeAsync();
        await ImportBaselineAsync(
            session,
            ModuleSystemWorkbenchTestData.Export(
                applicationStartupDurationMs: baselineStartupDurationMs));

        var cut = context.Render<ModuleWorkbenchPerformance>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/performance")));

        cut.Find(".ms-baseline-stats dd").TextContent.Should().Contain("Workbench:Unavailable");
    }

    [Fact]
    public async Task Blocking_chain_renders_each_record_and_highlights_a_deep_linked_span()
    {
        var workSpans = Enumerable.Range(0, 12)
            .Select(index => new ModuleDiagnosticsTraceSpan
            {
                SpanId = $"work-span-{index:D2}",
                Kind = ModuleDiagnosticsTraceSpanKind.StartupWork,
                ModuleKey = ModuleSystemWorkbenchTestData.BetaKey,
                WorkItemId = $"work-{index:D2}",
                Name = $"work-{index:D2}",
                StartedOffsetMs = index,
                EndedOffsetMs = index + 1
            })
            .ToArray();
        var barrierSpan = new ModuleDiagnosticsTraceSpan
        {
            SpanId = "barrier-span",
            Kind = ModuleDiagnosticsTraceSpanKind.StartupBarrier,
            Barrier = ModuleStartupWorkBarrier.BeforePostConfigureServices,
            StartedOffsetMs = 12,
            EndedOffsetMs = 13
        };
        var unrelatedSpan = new ModuleDiagnosticsTraceSpan
        {
            SpanId = "unrelated-span",
            Kind = ModuleDiagnosticsTraceSpanKind.SystemStage,
            StartedOffsetMs = 13,
            EndedOffsetMs = 14
        };
        var blockingChain = workSpans.Select((span, index) => new ModuleBlockingChainSegment
        {
            SegmentId = $"segment-{index:D2}",
            BarrierSpanId = barrierSpan.SpanId,
            WorkItemId = span.WorkItemId!,
            WorkSpanId = span.SpanId,
            ModuleKey = ModuleSystemWorkbenchTestData.BetaKey,
            Barrier = ModuleStartupWorkBarrier.BeforePostConfigureServices,
            BlockingDurationMs = 12 - index,
            IsBarrierReleaser = index == workSpans.Length - 1
        }).ToImmutableArray();
        var snapshot = ModuleSystemWorkbenchTestData.Snapshot() with
        {
            TraceSpans = [.. workSpans, barrierSpan, unrelatedSpan],
            BlockingChain = blockingChain
        };
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(
            ModuleSystemWorkbenchTestData.Calls(snapshot: () => Result.Success(snapshot)));
        await session.InitializeAsync();

        var performance = context.Render<ModuleWorkbenchPerformance>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, $"/performance?span={workSpans[11].SpanId}")));

        var barrierRows = performance.FindAll(".ms-block-row")
            .Where(row => row.TextContent.Contains("Enums:Barrier:BeforePostConfigureServices", StringComparison.Ordinal));
        barrierRows.Should().HaveCount(workSpans.Length);
        performance.Find($"button[data-span-id='{workSpans[11].SpanId}']").GetAttribute("aria-pressed").Should().Be("true");
    }

    [Fact]
    public async Task Waterfall_interval_can_drive_selection_and_focus_without_losing_exact_timing()
    {
        await using var context = new ModuleSystemWorkbenchUiTestContext();
        await using var session = new ModuleSystemWorkbenchSession(ModuleSystemWorkbenchTestData.Calls());
        await session.InitializeAsync();
        var cut = context.Render<ModuleCompositionWaterfall>(parameters => parameters
            .Add(component => component.Session, session)
            .Add(component => component.Route, CreateRoute(context, "/performance?span=span-alpha")));

        var navigation = context.Services.GetRequiredService<NavigationManager>();
        cut.Find("button[data-span-id='span-alpha']").GetAttribute("aria-pressed").Should().Be("true");
        cut.Find(".ms-wf-selection").TextContent.Should().Contain("AlphaModule");
        cut.Find(".ms-wf-selection a").GetAttribute("href").Should().Contain("tab=timing");
        cut.FindAll(".ms-wf-zoom button")[1].Click();

        new Uri(navigation.Uri).Query.Should().Contain("zoom=2").And.Contain("span=span-alpha");
    }

    private static void AddOperationalAccess(IServiceCollection services, string environmentName)
    {
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(environmentName));
        services.AddSingleton<IOptions<ModuleShellUIOption>>(Options.Create(new ModuleShellUIOption()));
        services.AddSingleton<IOptions<ModuleSystemUIOption>>(Options.Create(new ModuleSystemUIOption()));
        services.AddSingleton<OperationalPageAccessEvaluator>();
        services.AddSingleton<OperationalPageAccessPolicy<ModuleSystemUIOption>>();
    }

    private static ModuleWorkbenchRoute CreateRoute(ModuleSystemWorkbenchUiTestContext context, string suffix = "")
    {
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"/module-system-dashboard{suffix}");
        return new ModuleWorkbenchRoute(navigation);
    }

    private static async Task ImportBaselineAsync(
        ModuleSystemWorkbenchSession session,
        ModuleDiagnosticsExport export)
    {
        var json = JsonSerializer.Serialize(export);
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        await session.ImportBaselineAsync(stream, Xunit.TestContext.Current.CancellationToken);
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _originalUiCulture = CultureInfo.CurrentUICulture;

        internal CultureScope(string cultureName)
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _originalCulture;
            CultureInfo.CurrentUICulture = _originalUiCulture;
        }
    }
}
