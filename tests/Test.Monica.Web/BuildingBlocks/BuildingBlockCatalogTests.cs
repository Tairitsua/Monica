using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.BuildingBlocks.Abstractions;
using Monica.BuildingBlocks.Facades;
using Monica.BuildingBlocks.Models;
using Monica.BuildingBlocks.Services;
using Monica.BuildingBlocks.Services.Support;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core;
using Monica.Core.Execution;
using Monica.Core.Results;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.TypeDiscovery.Models;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Events;
using Monica.JobScheduler.Seeder.Abstractions;
using Monica.Modules;
using Monica.Testing.Authorization;
using NSubstitute;
using Xunit;

namespace Test.Monica.BuildingBlocks;

public sealed class BuildingBlockCatalogTests
{
    [Theory]
    [InlineData(typeof(OptionsManagedNaming), "issued-managed-options")]
    [InlineData(typeof(OptionsStartupNaming), "issued-startup-options")]
    public void ConfigurationNaming_WhenPrefixed_ShouldPassGlobalStrictAndPreserveDefinitionIdentity(Type type, string definitionKey)
    {
        var catalog = CreateNamingCatalog(type, BuildingBlockNamingMode.Strict);

        var unit = Assert.IsType<ConfigurationBuildingBlock>(catalog.FindByFullName(type.FullName));
        Assert.Equal(definitionKey, unit.DefinitionKey);
        Assert.DoesNotContain(unit.Alerts, alert => alert.Source == "NamingConvention");
    }

    [Theory]
    [InlineData(typeof(LegacyNamingOptions), "Prefix: Options")]
    [InlineData(typeof(DependencyDomainService), "Prefix: DomainService")]
    [InlineData(typeof(DomainPricing), "Prefix: DomainService")]
    [InlineData(typeof(PrioritySeederHostedService), "Prefix: Seeder")]
    [InlineData(typeof(HostedServicePoll), "Prefix: BackgroundService")]
    [InlineData(typeof(BackgroundServiceConnection), "Prefix: HostedService")]
    [InlineData(typeof(ApprovalResource), "Prefix: Resource")]
    [InlineData(typeof(ApproveCommand), "Prefix: CommandHandler")]
    [InlineData(typeof(ApprovalQuery), "Prefix: QueryHandler")]
    [InlineData(typeof(IApprovalEndpoint), "Suffix: QueryApi")]
    public void DefaultNamingRule_WhenGlobalStrict_ShouldRejectInvalidName(Type type, string expectedRule)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => CreateNamingCatalog(type, BuildingBlockNamingMode.Strict));

        Assert.Contains(expectedRule, exception.Message);
    }

    [Theory]
    [InlineData(typeof(DomainServiceApprovalCaller))]
    [InlineData(typeof(SeederDefaults))]
    [InlineData(typeof(BackgroundServicePoll))]
    [InlineData(typeof(HostedServiceConnection))]
    [InlineData(typeof(CommandHandlerApprove))]
    [InlineData(typeof(QueryHandlerGetApproval))]
    [InlineData(typeof(ResourceApproval))]
    [InlineData(typeof(IOrderingCommandApi))]
    public void DefaultNamingRule_WhenPurposeMatchesContract_ShouldAcceptName(Type type)
    {
        var unit = CreateNamingCatalog(type, BuildingBlockNamingMode.Strict).GetAll().Single();
        Assert.DoesNotContain(unit.Alerts, alert => alert.Source == "NamingConvention");
    }

    [Fact]
    public void DomainServiceNaming_WhenOnlyDomainIsPrefixed_ShouldRetainServiceIdentityInWarningMode()
    {
        var catalog = CreateNamingCatalog(typeof(DomainPricing), BuildingBlockNamingMode.Warning);
        var service = Assert.Single(catalog.GetAll<DomainServiceBuildingBlock>());
        Assert.Equal(typeof(DomainPricing), service.ClrType);
        Assert.Contains(service.Alerts, alert => alert.Source == "NamingConvention" && alert.Level == EAlertLevel.Warning);
    }

    [Fact]
    public void ResourceNaming_WhenPrefixIsMissing_ShouldRetainResourceIdentityInWarningMode()
    {
        var logger = Substitute.For<ILogger>();
        var catalog = CreateNamingCatalog(typeof(ApprovalResource), BuildingBlockNamingMode.Warning, logger: logger);
        var resource = Assert.Single(catalog.GetAll<ResourceServiceBuildingBlock>());
        Assert.Contains(resource.Alerts, alert => alert.Source == "NamingConvention" && alert.Level == EAlertLevel.Warning);
        Assert.Contains(logger.ReceivedCalls(), call => call.GetArguments() is [LogLevel.Warning, ..]);
        Assert.DoesNotContain(logger.ReceivedCalls(), call => call.GetArguments() is [LogLevel.Error, ..]);
    }

    [Fact]
    public void HostedServiceNaming_WhenWarningDisabledOrOverridden_ShouldFollowCatalogOptions()
    {
        var type = typeof(HostedServicePoll);
        var warning = CreateNamingCatalog(type, BuildingBlockNamingMode.Warning).GetAll().Single();
        Assert.Contains(warning.Alerts, alert => alert.Source == "NamingConvention" && alert.Level == EAlertLevel.Warning);
        var disabled = CreateNamingCatalog(type, BuildingBlockNamingMode.Strict, enabled: false).GetAll().Single();
        Assert.DoesNotContain(disabled.Alerts, alert => alert.Source == "NamingConvention");
        var custom = CreateNamingCatalog(type, BuildingBlockNamingMode.Strict, new() { Suffix = "Poll" },
            ruleKind: BuildingBlockKind.HostedService).GetAll().Single();
        Assert.DoesNotContain(custom.Alerts, alert => alert.Source == "NamingConvention");
    }

    [Fact]
    public void ConfigurationNaming_WhenGlobalWarning_ShouldRetainUnitWithPrefixDiagnostic()
    {
        var catalog = CreateNamingCatalog(typeof(LegacyNamingOptions), BuildingBlockNamingMode.Warning);

        var unit = Assert.IsType<ConfigurationBuildingBlock>(catalog.FindByFullName(typeof(LegacyNamingOptions).FullName));
        var alert = Assert.Single(unit.Alerts, item => item.Source == "NamingConvention");
        Assert.Equal(EAlertLevel.Warning, alert.Level);
        Assert.Contains("Prefix: Options", alert.Message);
    }

    [Fact]
    public void ConfigurationNaming_WhenCategoryOverridesGlobalMode_ShouldUseExplicitRule()
    {
        var rule = new BuildingBlockNamingRule { Prefix = "Options", Mode = BuildingBlockNamingMode.Warning };
        var catalog = CreateNamingCatalog(typeof(LegacyNamingOptions), BuildingBlockNamingMode.Strict, rule);

        var unit = Assert.IsType<ConfigurationBuildingBlock>(catalog.FindByFullName(typeof(LegacyNamingOptions).FullName));
        Assert.Equal(EAlertLevel.Warning, Assert.Single(unit.Alerts, alert => alert.Source == "NamingConvention").Level);

        rule = new BuildingBlockNamingRule { Suffix = "Options" };
        var overridden = CreateNamingCatalog(typeof(LegacyNamingOptions), BuildingBlockNamingMode.Strict, rule);
        Assert.DoesNotContain(overridden.GetAll().Single().Alerts, alert => alert.Source == "NamingConvention");
        Assert.Throws<InvalidOperationException>(() => CreateNamingCatalog(typeof(OptionsManagedNaming), BuildingBlockNamingMode.Strict, rule));
    }

    [Theory]
    [InlineData(false, BuildingBlockNamingMode.Strict)]
    [InlineData(true, BuildingBlockNamingMode.Disable)]
    public void ConfigurationNaming_WhenValidationDisabled_ShouldRetainLegacyNameWithoutAlert(bool enabled, BuildingBlockNamingMode mode)
    {
        var catalog = CreateNamingCatalog(typeof(LegacyNamingOptions), mode, enabled: enabled);

        Assert.DoesNotContain(catalog.GetAll().Single().Alerts, alert => alert.Source == "NamingConvention");
    }

    [Fact]
    public void Discovery_WhenHandlersCloseDiscoveredGenericEvents_ShouldLinkEachExactPayloadOnce()
    {
        var catalog = CreateCatalog(
            typeof(EventChanged<>), typeof(DistributedEventHandlerTextChanged),
            typeof(LocalEventHandlerTextChanged), typeof(DistributedEventHandlerNumberChanged));

        var textEvent = catalog.FindByFullName<DomainEventBuildingBlock>(typeof(EventChanged<string>).FullName)!;
        var numberEvent = catalog.FindByFullName<DomainEventBuildingBlock>(typeof(EventChanged<int>).FullName)!;
        catalog.GetAll<DomainEventBuildingBlock>().Should().HaveCount(2);
        catalog.FindByFullName(typeof(EventChanged<>).FullName).Should().BeNull();
        textEvent.ClrType.Should().Be(typeof(EventChanged<string>));
        textEvent.MetadataTitle.Should().Be("Changed payload");
        numberEvent.ClrType.Should().Be(typeof(EventChanged<int>));
        catalog.FindByName(typeof(EventChanged<>).Name).Should().BeNull();

        foreach (var handlerType in new[] { typeof(DistributedEventHandlerTextChanged), typeof(LocalEventHandlerTextChanged) })
        {
            var handler = catalog.FindByFullName(handlerType.FullName)!;
            handler.Dependencies.Should().Contain(textEvent);
            handler.Alerts.Should().NotContain(alert => alert.Source == "EventTypeAssociation");
        }

        catalog.FindByFullName(typeof(DistributedEventHandlerNumberChanged).FullName)!
            .Dependencies.Should().Contain(numberEvent);
    }

    [Fact]
    public void Discovery_WhenGenericEventDefinitionIsOutsideDiscovery_ShouldRetainAssociationWarning()
    {
        var catalog = CreateCatalog(typeof(DistributedEventHandlerTextChanged));

        catalog.GetAll<DomainEventBuildingBlock>().Should().BeEmpty();
        catalog.FindByFullName(typeof(DistributedEventHandlerTextChanged).FullName)!
            .Alerts.Should().ContainSingle(alert => alert.Source == "EventTypeAssociation");
    }

    [Fact]
    public async Task Discovery_WhenHandlersShareAnApi_ShouldRetainEntriesRequirementsAndDependencies()
    {
        var catalog = CreateCatalog(typeof(IOrderingCommandApi), typeof(CommandHandlerApprove),
            typeof(CommandHandlerReject), typeof(QueryHandlerGetApproval), typeof(ResourceApproval),
            typeof(DependencyDomainService), typeof(DomainServiceApprovalCaller));
        var contract = Assert.Single(catalog.GetAll<ApplicationContractBuildingBlock>());
        var commands = catalog.GetAll<CommandHandlerBuildingBlock>();
        var query = Assert.Single(catalog.GetAll<QueryHandlerBuildingBlock>());
        var resource = Assert.Single(catalog.GetAll<ResourceServiceBuildingBlock>());
        Assert.Equal(2, commands.Count);
        Assert.Equal(4, catalog.GetAll<ApplicationServiceBuildingBlock>().Count);
        Assert.Empty(contract.ExecutionPoints);
        Assert.All(catalog.GetAll<ApplicationServiceBuildingBlock>(), service =>
            Assert.Equal([ApplicationExecutionPoints.Operation.Value], service.ExecutionPoints));
        Assert.All(commands, command => Assert.Equal(typeof(IOrderingCommandApi), command.ContractType));
        Assert.Null(query.ContractType);
        Assert.Null(resource.ContractType);
        contract.Dependencies.Select(unit => unit.Key).Should().BeEquivalentTo(commands.Select(command => command.Key));
        Assert.Contains(catalog.FindByFullName(typeof(DomainServiceApprovalCaller).FullName)!.Dependencies,
            unit => unit == contract);

        var approval = Assert.Single(contract.Methods, method => method.MethodName == nameof(IOrderingCommandApi.ApproveAsync));
        Assert.Equal(typeof(Task<Result>), approval.ReturnType);
        Assert.Equal([typeof(ApprovalInput), typeof(CancellationToken)], approval.Parameters.Select(parameter => parameter.ParameterType));
        Assert.Equal(["ORD-APPROVE"], approval.RequirementIds);
        var approve = Assert.Single(commands, unit => unit.ClrType == typeof(CommandHandlerApprove));
        Assert.Contains(approve.Dependencies, unit => unit.ClrType == typeof(DependencyDomainService));
        Assert.Equal(["ORD-LOCAL-APPROVE"], Assert.Single(approve.Methods).RequirementIds);
        Assert.Equal(nameof(QueryHandlerGetApproval.GetApprovalAsync), Assert.Single(query.Methods).MethodName);

        Assert.Equal(["ORD-READ", "ORD-WRITE"], resource.RequirementIds.OrderBy(id => id));
        var detail = await CreateService(catalog).GetDetailAsync(resource.Key, TestContext.Current.CancellationToken);
        Assert.Equal(2, detail.Methods.Count);
        Assert.Equal(["ORD-READ"], Assert.Single(detail.Methods, item => item.Name == nameof(ResourceApproval.GetAsync)).RequirementIds);
        Assert.Equal(["ORD-WRITE"], Assert.Single(detail.Methods, item => item.Name == nameof(ResourceApproval.UpdateAsync)).RequirementIds);
    }

    [Fact]
    public void Posture_WhenOneSetupFails_ShouldPreserveOtherDefinitionsAndInactivePlacement()
    {
        var model = Substitute.For<IApplicationModel>();
        model.Domains.Returns(new Dictionary<string, ApplicationDomainDefinition>());
        model.Roles.Returns(new Dictionary<string, ApplicationRoleDefinition>());
        model.RoleApplications.Returns(new Dictionary<string, string> { ["worker"] = "app" });
        model.Operations.Returns(new Dictionary<string, ApplicationOperationDefinition>());
        model.IsRoleActive("worker").Returns(true);
        var source = Substitute.For<IRuntimeResourceSource>();
        var now = DateTime.UtcNow;
        var first = new RuntimeResource("one", "generation", "First", typeof(FirstSetup), null, "worker",
            "Running", RuntimeResourceHealth.Healthy, now, now);
        source.GetResources().Returns(new[]
        {
            first,
            first with { InstanceId = "two", Health = RuntimeResourceHealth.Unhealthy, Reason = "failed" },
            first with { InstanceId = "other", ResourceType = typeof(SecondSetup) }
        });
        var runtime = new BuildingBlockRuntimeProjection(model, [source]);
        var ownership = new BuildingBlockStructuralOwnership(BuildingBlockStructuralTier.Role, "assembly", "domain", "worker");
        var failed = runtime.Posture(typeof(FirstSetup), ownership);
        Assert.Equal(BuildingBlockRuntimeStatus.Unhealthy, failed.Status);
        Assert.Equal("failed", failed.FaultSummary);
        Assert.Equal(BuildingBlockRuntimeStatus.Healthy, runtime.Posture(typeof(SecondSetup), ownership).Status);
        Assert.Equal(BuildingBlockRuntimeStatus.Unobserved, runtime.Posture(typeof(object), ownership).Status);
        Assert.Equal(BuildingBlockRuntimeStatus.Inactive, runtime.Posture(typeof(object), ownership with { RoleId = "remote" }).Status);
    }

    private sealed class FirstSetup;
    private sealed class SecondSetup;

    [Fact]
    public async Task GetDetail_WhenMethodsHaveDifferentRolesAndBindings_ShouldProjectEachOperationIndependently()
    {
        var catalog = CreateCatalog(typeof(IOrderingCommandApi), typeof(CommandHandlerApprove), typeof(CommandHandlerReject));
        var model = Substitute.For<IApplicationModel>();
        model.Domains.Returns(new Dictionary<string, ApplicationDomainDefinition>());
        model.Roles.Returns(new Dictionary<string, ApplicationRoleDefinition>());
        model.RoleApplications.Returns(new Dictionary<string, string>());
        model.Dependencies.Returns(Array.Empty<ApplicationDependencyDefinition>());
        const string rejectId = "Ordering.Command.Reject";
        var approve = new ApplicationOperationDefinition("Ordering.Command.Approve", "Ordering", "orders",
            nameof(IOrderingCommandApi.ApproveAsync), OperationIntent.Command, OperationPlacement.LocalWhenAvailable,
            typeof(IOrderingCommandApi).GetMethod(nameof(IOrderingCommandApi.ApproveAsync)), null, null,
            ExecutionBinding(typeof(CommandHandlerApprove), nameof(CommandHandlerApprove.ApproveAsync)));
        var reject = new ApplicationOperationDefinition(rejectId, "Ordering", "reviews",
            nameof(IOrderingCommandApi.RejectAsync), OperationIntent.Command, OperationPlacement.LocalWhenAvailable,
            typeof(IOrderingCommandApi).GetMethod(nameof(IOrderingCommandApi.RejectAsync)),
            new("POST", "approval/reject", "public", ApiRequestBinding.Body, [OperationParameterSource.Body]),
            new("POST", "_monica/internal/v1/" + rejectId, "internal", ApiRequestBinding.Body, [OperationParameterSource.RpcArgument]),
            ExecutionBinding(typeof(CommandHandlerReject), nameof(CommandHandlerReject.RejectAsync)));
        model.Operations.Returns(new[] { approve, reject }.ToDictionary(op => op.OperationId));
        var service = CreateService(catalog, model: model);

        var detail = await service.GetDetailAsync(typeof(IOrderingCommandApi).FullName!, TestContext.Current.CancellationToken);
        Assert.Null(detail.Summary.Runtime!.EffectiveRoleId);
        Assert.Null(detail.Summary.Exposure);
        Assert.Equal(2, detail.Summary.Dependencies.Count);
        Assert.Equal(new BuildingBlockOperationSummary(approve.OperationId, "orders", OperationIntent.Command,
            ApplicationOperationExposure.LocalOnly), detail.Methods[0].Operation);
        var dual = ApplicationOperationExposure.Internal | ApplicationOperationExposure.PublicHttp;
        Assert.Equal(new BuildingBlockOperationSummary(rejectId, "reviews", OperationIntent.Command, dual), detail.Methods[1].Operation);
        var implementation = await service.GetDetailAsync(typeof(CommandHandlerReject).FullName!, TestContext.Current.CancellationToken);
        Assert.Equal(dual, implementation.Summary.Exposure);
        Assert.Equal(detail.Methods[1].Operation, Assert.Single(implementation.Methods).Operation);

        static IOperationExecutionBinding ExecutionBinding(Type type, string name)
        {
            var binding = Substitute.For<IOperationExecutionBinding>();
            binding.ImplementationType.Returns(type);
            binding.Method.Returns(type.GetMethod(name)!);
            return binding;
        }
    }

    [Fact]
    public void Discovery_WhenOnlyUnannotatedApplicationTypesArePresent_ShouldSkipThem()
    {
        var catalog = CreateCatalog(typeof(ApprovalInput), typeof(CommonApplicationInfrastructure),
            typeof(ApplicationService), typeof(CommandHandler), typeof(QueryHandler<>), typeof(ResourceService),
            typeof(StandaloneApplicationService), typeof(HandwrittenApiClient));

        Assert.Empty(catalog.GetAll());
    }

    [Theory]
    [InlineData(typeof(DistributedEventHandlerSingleChanged), "eventbus.distributed-handler")]
    [InlineData(typeof(DistributedEventHandlerBatchChanged), "eventbus.distributed-batch-handler")]
    public void Discovery_WhenDistributedHandlerUsesSharedPrefix_ShouldAcceptSingleAndBatchConsumers(
        Type handlerType, string executionPoint)
    {
        var catalog = CreateNamingCatalog(handlerType, BuildingBlockNamingMode.Strict);

        var handler = catalog.GetAll<DistributedEventHandlerBuildingBlock>().Should().ContainSingle().Which;
        handler.EventType.Should().Be(typeof(EventChanged<string>));
        handler.Kind.Should().Be(BuildingBlockKind.DistributedEventHandler);
        handler.ExecutionPoints.Should().Equal(executionPoint);
        handler.Alerts.Should().NotContain(alert => alert.Source == "NamingConvention");
    }

    [Fact]
    public void GetDomainEvents_WhenClosedPayloadHasRecursiveProperties_ShouldTerminateItsSampleGraph()
    {
        var catalog = CreateCatalog(typeof(EventChanged<>), typeof(DistributedEventHandlerNodeChanged));

        var descriptor = CreateService(catalog).GetDomainEvents().Should().ContainSingle().Which;

        var payload = descriptor.Structure.Should().BeOfType<EventChanged<HierarchyNode>>().Which;
        payload.Value.Should().NotBeNull();
        payload.Value!.Parent.Should().BeNull();
    }

    [Fact]
    public void Discovery_normalizes_explicit_metadata_and_requirement_identifiers()
    {
        var catalog = CreateCatalog(typeof(ResourceAnnotated), typeof(ResourceInheritedMetadata));

        var unit = catalog.FindByFullName(typeof(ResourceAnnotated).FullName);

        unit.Should().NotBeNull();
        unit!.HasExplicitMetadata.Should().BeTrue();
        unit.MetadataTitle.Should().Be("Approve Order");
        unit.Title.Should().Be("Approve Order");
        unit.Owner.Should().Be("Ordering Team");
        unit.Tags.Should().Equal("ordering", "approval");
        unit.RequirementIds.Should().Equal("ord-req-001", "ORD-REQ-002");
        unit.Alerts.Should().BeEmpty();

        var inheritedUnit = catalog.FindByFullName(typeof(ResourceInheritedMetadata).FullName);
        inheritedUnit.Should().NotBeNull();
        inheritedUnit!.HasExplicitMetadata.Should().BeFalse();
        inheritedUnit.MetadataTitle.Should().BeNull();
    }

    [Fact]
    public void Discovery_records_warnings_for_malformed_explicit_annotations()
    {
        var catalog = CreateCatalog(typeof(ResourceMalformed));

        var unit = catalog.FindByFullName(typeof(ResourceMalformed).FullName);

        unit.Should().NotBeNull();
        unit!.HasExplicitMetadata.Should().BeTrue();
        unit.MetadataTitle.Should().BeNull();
        unit.Title.Should().Be(nameof(ResourceMalformed));
        unit.Tags.Should().Equal("valid");
        unit.RequirementIds.Should().BeEmpty();
        unit.Alerts.Select(alert => alert.Source).Should().BeEquivalentTo(
            "BuildingBlock.Metadata.Title.Empty",
            "BuildingBlock.Metadata.Tag.Empty",
            "BuildingBlock.Requirement.Id.Empty");
    }

    [Fact]
    public void Discovery_preserves_specific_category_priority_for_multi_role_types()
    {
        var catalog = CreateCatalog(
            typeof(CommandHandlerPrioritySeeder),
            typeof(PrioritySeederHostedService));

        catalog.GetAll().Should().HaveCount(2);
        catalog.FindByFullName(typeof(CommandHandlerPrioritySeeder).FullName)
            .Should().BeOfType<CommandHandlerBuildingBlock>();
        catalog.FindByFullName(typeof(PrioritySeederHostedService).FullName)
            .Should().BeOfType<SeederBuildingBlock>();
    }

    [Fact]
    public void Dashboard_reports_independent_coverage_and_dependency_health()
    {
        var documentation = Substitute.For<IXmlDocumentationService>();
        documentation.GetTypeDocumentation(typeof(DependencyDomainService)).Returns("Dependency documentation.");
        var catalog = CreateCatalog(
            documentation,
            typeof(CompleteDomainService),
            typeof(DependencyDomainService));
        var service = CreateService(catalog);

        var dashboard = service.GetDashboard();

        dashboard.TotalBuildingBlocks.Should().Be(2);
        dashboard.DistinctKinds.Should().Be(1);
        Metric(dashboard, BuildingBlockCoverageKind.Metadata).Percentage.Should().Be(50m);
        Metric(dashboard, BuildingBlockCoverageKind.Description).Percentage.Should().Be(100m);
        Metric(dashboard, BuildingBlockCoverageKind.Ownership).Percentage.Should().Be(50m);
        Metric(dashboard, BuildingBlockCoverageKind.Requirements).Percentage.Should().Be(50m);
        dashboard.Dependencies.EdgeCount.Should().Be(1);
        dashboard.Dependencies.IsolatedBuildingBlockCount.Should().Be(0);
        dashboard.CoverageGaps.Should().ContainSingle(gap =>
            gap.BuildingBlock.Key == typeof(DependencyDomainService).FullName
            && gap.MissingCoverage.Contains(BuildingBlockCoverageKind.Metadata)
            && gap.MissingCoverage.Contains(BuildingBlockCoverageKind.Ownership)
            && gap.MissingCoverage.Contains(BuildingBlockCoverageKind.Requirements));
    }

    [Fact]
    public void Description_ShouldPreserveSourcesAndApplyMetadataConfigurationXmlPrecedence()
    {
        var documentation = Substitute.For<IXmlDocumentationService>();
        documentation.GetTypeDocumentation(typeof(AllDescriptionSourcesOptions)).Returns("XML all.");
        documentation.GetTypeDocumentation(typeof(ConfigurationDescriptionOptions)).Returns("XML configuration.");
        documentation.GetTypeDocumentation(typeof(XmlDescriptionOptions)).Returns("XML only.");

        var catalog = CreateCatalog(
            documentation,
            typeof(AllDescriptionSourcesOptions),
            typeof(ConfigurationDescriptionOptions),
            typeof(XmlDescriptionOptions));

        var all = catalog.FindByFullName<ConfigurationBuildingBlock>(typeof(AllDescriptionSourcesOptions).FullName)!;
        all.MetadataDescription.Should().Be("Metadata wins.");
        all.ConfigurationDescription.Should().Be("Configuration fallback.");
        all.XmlDocumentationDescription.Should().Be("XML all.");
        all.Description.Should().Be("Metadata wins.");

        var configuration = catalog.FindByFullName<ConfigurationBuildingBlock>(typeof(ConfigurationDescriptionOptions).FullName)!;
        configuration.MetadataDescription.Should().BeNull();
        configuration.ConfigurationDescription.Should().Be("Configuration wins.");
        configuration.XmlDocumentationDescription.Should().Be("XML configuration.");
        configuration.Description.Should().Be("Configuration wins.");

        var xml = catalog.FindByFullName<ConfigurationBuildingBlock>(typeof(XmlDescriptionOptions).FullName)!;
        xml.MetadataDescription.Should().BeNull();
        xml.ConfigurationDescription.Should().BeNull();
        xml.XmlDocumentationDescription.Should().Be("XML only.");
        xml.Description.Should().Be("XML only.");
    }

    [Fact]
    public void CreateAnalyzed_ShouldEnrichConfigurationReloadBehaviorAfterConnectionsExist()
    {
        const string definitionKey = "Test.ReloadableOptions";
        var definition = CreateDefinition(definitionKey);
        var registry = Substitute.For<IConfigurationDefinitionRegistry>();
        registry.TryGet(definitionKey, out Arg.Any<ConfigurationDefinition?>())
            .Returns(callInfo =>
            {
                callInfo[1] = definition;
                return true;
            });
        var options = new ModuleBuildingBlocksOption();

        _ = BuildingBlockCatalog.CreateAnalyzed(
            options,
            options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance,
            new[]
            {
                CreateShape(typeof(ReloadableOptions)),
                CreateShape(typeof(ReloadableOptionsConsumer))
            },
            registry);

        registry.Received(1).Register(Arg.Is<ConfigurationDefinition>(registered =>
            registered.DefinitionKey == definitionKey
            && registered.ReloadBehavior == ConfigurationReloadBehavior.OnlineReloadable
            && registered.ReloadBehaviorObservationKind == ConfigurationReloadBehaviorObservationKind.Inferred));
    }

    [Theory]
    [InlineData(null, EConfigurationUsageType.Unknown)]
    [InlineData(typeof(FrozenOptionsConsumer), EConfigurationUsageType.Offline)]
    [InlineData(typeof(FrozenSnapshotConsumer), EConfigurationUsageType.OnlineSnapshot)]
    [InlineData(typeof(FrozenMonitorConsumer), EConfigurationUsageType.OnlineMonitor)]
    public void StartupConfiguration_ShouldKeepRestartSemanticsRegardlessOfConsumerAccessor(
        Type? consumerType, EConfigurationUsageType usage)
    {
        const string definitionKey = "Test.FrozenOptions";
        var definition = CreateDefinition(definitionKey) with
        {
            Kind = ConfigurationKind.Startup,
            ReloadBehavior = ConfigurationReloadBehavior.RequiresRestart,
            ReloadBehaviorObservationKind = ConfigurationReloadBehaviorObservationKind.Declared
        };
        var registry = Substitute.For<IConfigurationDefinitionRegistry>();
        registry.TryGet(definitionKey, out Arg.Any<ConfigurationDefinition?>()).Returns(call =>
        {
            call[1] = definition;
            return true;
        });
        var types = consumerType is null ? new[] { typeof(OptionsFrozen) } : [typeof(OptionsFrozen), consumerType];
        var options = new ModuleBuildingBlocksOption();
        var catalog = BuildingBlockCatalog.CreateAnalyzed(options, options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance, types.Select(CreateShape).ToArray(), registry);

        var unit = catalog.FindByFullName<ConfigurationBuildingBlock>(typeof(OptionsFrozen).FullName)!;
        if (consumerType is null) Assert.Empty(unit.ConfigurationDependencies);
        else
        {
            var dependency = Assert.Single(unit.ConfigurationDependencies);
            Assert.Equal(consumerType, dependency.Key.ClrType);
            Assert.Equal(usage, dependency.Value);
        }
        Assert.True(unit.IsOffline);
        Assert.Equal(ConfigurationReloadBehavior.RequiresRestart, unit.InferredReloadBehavior);
        Assert.DoesNotContain(unit.Alerts, alert => alert.Source == "ConfigurationReloadBehaviorInference");
        registry.DidNotReceive().Register(Arg.Any<ConfigurationDefinition>());
    }

    [Fact]
    public void AttachDocumentation_applies_once_and_keeps_analysis_results_observable()
    {
        var documentation = Substitute.For<IXmlDocumentationService>();
        documentation.GetTypeDocumentation(typeof(XmlDescriptionOptions)).Returns("First application.");
        var options = new ModuleBuildingBlocksOption();
        var catalog = BuildingBlockCatalog.CreateAnalyzed(
            options,
            options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance,
            [CreateShape(typeof(XmlDescriptionOptions))],
            configurationDefinitionRegistry: null);

        catalog.AttachDocumentation(documentation);
        catalog.AttachDocumentation(null);

        catalog.FindByFullName<ConfigurationBuildingBlock>(typeof(XmlDescriptionOptions).FullName)!
            .XmlDocumentationDescription.Should().Be("First application.");
    }

    [Fact]
    public void DiscoveryPlan_ShouldPublishExactlyOnceAndRejectPartialReads()
    {
        var plan = new BuildingBlockDiscoveryPlan();

        Action readBeforePublish = () => _ = plan.GetRequiredSnapshot();
        readBeforePublish.Should().Throw<InvalidOperationException>()
            .WithMessage("*discovery has not completed*");

        plan.Publish([CreateShape(typeof(ResourceAnnotated))]);
        plan.GetRequiredSnapshot().Should().ContainSingle(shape =>
            shape.Type == typeof(ResourceAnnotated));

        Action publishAgain = () => plan.Publish([CreateShape(typeof(ResourceResolver))]);
        publishAgain.Should().Throw<InvalidOperationException>()
            .WithMessage("*published more than once*");
        plan.GetRequiredSnapshot().Should().ContainSingle(shape =>
            shape.Type == typeof(ResourceAnnotated));
    }

    [Fact]
    public void Empty_catalog_reports_no_data_instead_of_full_coverage()
    {
        var service = CreateService(CreateCatalog());

        var dashboard = service.GetDashboard();

        dashboard.TotalBuildingBlocks.Should().Be(0);
        dashboard.DistinctKinds.Should().Be(0);
        dashboard.Kinds.Should().BeEmpty();
        dashboard.Coverage.Should().HaveCount(4)
            .And.OnlyContain(metric => metric.Covered == 0 && metric.Total == 0 && metric.Percentage == null);
        dashboard.CoverageGaps.Should().BeEmpty();
    }

    [Fact]
    public async Task Detail_resolves_each_requirement_independently_and_rejects_unsafe_links()
    {
        var catalog = CreateCatalog(typeof(ResourceResolver));
        var resolver = new TestRequirementLinkResolver(requirementId => requirementId switch
        {
            "REQ-RESOLVED" => new BuildingBlockRequirementLink("Resolved requirement", "/requirements/REQ-RESOLVED"),
            "REQ-UNSAFE" => new BuildingBlockRequirementLink("Unsafe requirement", "javascript:alert(1)"),
            _ => throw new InvalidOperationException("Resolver unavailable.")
        });
        var service = CreateService(catalog, resolver);

        var detail = await service.GetDetailAsync(
            typeof(ResourceResolver).FullName!,
            TestContext.Current.CancellationToken);

        detail.Requirements.Should().HaveCount(3);
        detail.Requirements[0].Should().BeEquivalentTo(new BuildingBlockRequirementReference
        {
            Id = "REQ-RESOLVED",
            Title = "Resolved requirement",
            Href = "/requirements/REQ-RESOLVED"
        });
        detail.Requirements[1].IsResolved.Should().BeFalse();
        detail.Requirements[1].Title.Should().Be("Unsafe requirement");
        detail.Requirements[2].Should().Match<BuildingBlockRequirementReference>(reference =>
            reference.Id == "REQ-FAILED"
            && reference.Title == "REQ-FAILED"
            && !reference.IsResolved);
    }

    [Fact]
    public async Task Facade_returns_serializable_projections_without_runtime_reflection_members()
    {
        var catalog = CreateCatalog(typeof(CompleteDomainService), typeof(DependencyDomainService));
        var service = CreateService(catalog);
        await using var serviceProvider = new ServiceCollection()
            .AddSingleton(service)
            .BuildServiceProvider();
        var facade = new BuildingBlocksFacade(
            TestPermissions.AllowAll(),
            NullLogger<BuildingBlocksFacade>.Instance,
            serviceProvider);

        var listResult = await facade.GetAllAsync();
        var dashboardResult = await facade.GetDashboardAsync();
        var detailResult = await facade.GetDetailAsync(
            typeof(CompleteDomainService).FullName!,
            TestContext.Current.CancellationToken);

        listResult.Status.Should().Be(ResultStatus.Ok);
        dashboardResult.Status.Should().Be(ResultStatus.Ok);
        detailResult.Status.Should().Be(ResultStatus.Ok);
        detailResult.Data!.Summary.Dependencies.Should().ContainSingle(dependency =>
            dependency.Key == typeof(DependencyDomainService).FullName);

        var serialized = JsonSerializer.Serialize(detailResult.Data);
        serialized.Should().NotContain("MethodInfo");
        serialized.Should().NotContain("RuntimeType");
        serialized.Should().NotContain("ConstructorParameterTypes");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(detailResult.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var summary = json.RootElement.GetProperty("summary");
        summary.GetProperty("kind").GetString().Should().Be("DomainService");
        summary.TryGetProperty("unitType", out _).Should().BeFalse();
    }

    private static BuildingBlockCoverageMetric Metric(
        BuildingBlockDashboardSnapshot dashboard,
        BuildingBlockCoverageKind kind)
    {
        return dashboard.Coverage.Single(metric => metric.Kind == kind);
    }

    private static BuildingBlockCatalog CreateCatalog(params Type[] types)
    {
        return CreateCatalog(null, types);
    }

    private static BuildingBlockCatalog CreateCatalog(
        IXmlDocumentationService? documentation,
        params Type[] types)
    {
        var options = new ModuleBuildingBlocksOption();
        var catalog = BuildingBlockCatalog.CreateAnalyzed(
            options,
            options.Naming,
            NullLogger<BuildingBlockCatalog>.Instance,
            types.Select(CreateShape),
            configurationDefinitionRegistry: null);
        catalog.AttachDocumentation(documentation);
        return catalog;
    }

    private static BuildingBlockCatalog CreateNamingCatalog(Type type, BuildingBlockNamingMode mode,
        BuildingBlockNamingRule? rule = null, bool enabled = true, BuildingBlockKind ruleKind = BuildingBlockKind.Configuration,
        ILogger? logger = null)
    {
        var options = new ModuleBuildingBlocksOption();
        options.Naming.Enabled = enabled;
        options.Naming.Mode = mode;
        if (rule is not null)
            options.Naming.Rules[ruleKind] = rule;
        return BuildingBlockCatalog.CreateAnalyzed(options, options.Naming,
            logger ?? NullLogger<BuildingBlockCatalog>.Instance, [CreateShape(type)], configurationDefinitionRegistry: null);
    }

    private static BusinessTypeShape CreateShape(Type type)
    {
        return (BusinessTypeShape)(Activator.CreateInstance(
            typeof(BusinessTypeShape),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [type],
            culture: null)
            ?? throw new InvalidOperationException("Could not create a business-type shape for the catalog test."));
    }

    private static BuildingBlockCatalogService CreateService(
        IBuildingBlockCatalog catalog,
        IBuildingBlockRequirementLinkResolver? resolver = null,
        IApplicationModel? model = null)
    {
        var application = new MonicaApplicationOptions
        {
            ProjectName = "Ordering.Api",
            AppId = "ordering-api",
            AppName = "Ordering Service",
            AppVersion = "2.3.0",
            DomainName = "Ordering"
        };

        var projections = new BuildingBlockProjectionService(
            catalog,
            application,
            resolver ?? new TestRequirementLinkResolver(_ => null),
            NullLogger<BuildingBlockProjectionService>.Instance, model);

        return new BuildingBlockCatalogService(catalog, projections);
    }

    private static ConfigurationDefinition CreateDefinition(string definitionKey)
    {
        return new ConfigurationDefinition
        {
            DefinitionKey = definitionKey,
            SectionPath = "Test:Reloadable",
            DisplayName = "Reloadable options",
            ClrTypeName = typeof(ReloadableOptions).AssemblyQualifiedName!,
            FromProject = "Test.Monica.BuildingBlocks",
            SchemaHash = "test",
            Root = new ConfigurationNodeDefinition
            {
                NodeKey = string.Empty,
                Name = nameof(ReloadableOptions),
                RelativePath = LogicalPath.Root,
                ConfigurationPath = "Test:Reloadable",
                ClrTypeName = typeof(ReloadableOptions).AssemblyQualifiedName!,
                NodeKind = ConfigurationNodeKind.Object
            }
        };
    }

    [BuildingBlockMetadata("  Approve Order  ",
        Owner = "  Ordering Team ",
        Tags = [" ordering ", "ORDERING", "approval"])]
    [BuildingBlockRequirement(" ord-req-001 ")]
    [BuildingBlockRequirement("ORD-REQ-001")]
    [BuildingBlockRequirement("ORD-REQ-002")]
    public sealed class ResourceAnnotated : ResourceService;

    [BuildingBlockMetadata("Inherited title")]
    public abstract class MetadataBase : ResourceService
    {
    }

    public sealed class ResourceInheritedMetadata : MetadataBase
    {
    }

    [BuildingBlockMetadata(" ", Tags = ["", " valid "])]
    [BuildingBlockRequirement(" ")]
    public sealed class ResourceMalformed : ResourceService;

    [BuildingBlockMetadata(
        "Complete service",
        Owner = "Ordering Team",
        Description = "Coordinates complete behavior.")]
    [BuildingBlockRequirement("ORD-REQ-100")]
    public sealed class CompleteDomainService(DependencyDomainService dependency) : DomainService
    {
        public DependencyDomainService Dependency { get; } = dependency;
    }

    public sealed class DomainPricing : DomainService;

    public sealed class DependencyDomainService : DomainService
    {
    }

    [BuildingBlockRequirement("REQ-RESOLVED")]
    [BuildingBlockRequirement("REQ-UNSAFE")]
    [BuildingBlockRequirement("REQ-FAILED")]
    public sealed class ResourceResolver : ResourceService;

    public sealed class CommandHandlerPrioritySeeder : CommandHandler, ISeeder
    {
        Task ISeeder.SeedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class CommonApplicationInfrastructure;

    [BuildingBlockMetadata("Changed payload")]
    public sealed class EventChanged<T> : IDomainEvent
    {
        public T? Value { get; set; }
    }

    public sealed class HierarchyNode
    {
        public HierarchyNode? Parent { get; set; }
    }

    public sealed class DistributedEventHandlerNodeChanged : IDistributedEventHandler<EventChanged<HierarchyNode>>
    {
        public Task HandleEventAsync(EventChanged<HierarchyNode> eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class DistributedEventHandlerTextChanged : IDistributedEventHandler<EventChanged<string>>
    {
        public Task HandleEventAsync(EventChanged<string> eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class LocalEventHandlerTextChanged : ILocalEventHandler<EventChanged<string>>
    {
        public Task HandleEventAsync(EventChanged<string> eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class DistributedEventHandlerNumberChanged : IDistributedEventHandler<EventChanged<int>>
    {
        public Task HandleEventAsync(EventChanged<int> eventData, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class DistributedEventHandlerSingleChanged : IDistributedEventHandler<EventChanged<string>>
    {
        public Task HandleEventAsync(EventChanged<string> eventData, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    public sealed class DistributedEventHandlerBatchChanged : IDistributedBatchEventHandler<EventChanged<string>>
    {
        public Task HandleBatchAsync(IReadOnlyList<EventChanged<string>> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    public sealed class ApprovalResource : ResourceService;
    public sealed class ApprovalQuery : QueryHandler;
    public sealed class ApproveCommand : CommandHandler;
    public sealed class StandaloneApplicationService : ApplicationService;

    public sealed class HandwrittenApiClient : IOrderingCommandApi
    {
        public Task<Result> ApproveAsync(ApprovalInput input, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<Result> RejectAsync(ApprovalInput input, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    public sealed class DomainServiceApprovalCaller(IOrderingCommandApi approval) : DomainService
    {
        public Task<Result> ApproveAsync(ApprovalInput input, CancellationToken cancellationToken)
            => approval.ApproveAsync(input, cancellationToken);
    }

    public sealed class SeederDefaults : ISeeder
    {
        public Task SeedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public class BackgroundServicePoll : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    public sealed class HostedServicePoll : BackgroundServicePoll;

    public class HostedServiceConnection : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class BackgroundServiceConnection : HostedServiceConnection;

    public sealed class PrioritySeederHostedService : ISeeder, IHostedService
    {
        public Task SeedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Configuration(Description = "Configuration fallback.")]
    [BuildingBlockMetadata("All description sources", Description = "Metadata wins.")]
    public sealed class AllDescriptionSourcesOptions;

    [Configuration("Naming:Managed", DefinitionKey = "issued-managed-options")]
    public sealed class OptionsManagedNaming;

    [Configuration("Naming:Startup", Kind = ConfigurationKind.Startup, DefinitionKey = "issued-startup-options")]
    public sealed class OptionsStartupNaming;

    [Configuration("Naming:Legacy")]
    public sealed class LegacyNamingOptions;

    [Configuration(Description = "Configuration wins.")]
    public sealed class ConfigurationDescriptionOptions;

    [Configuration]
    public sealed class XmlDescriptionOptions;

    [Configuration(DefinitionKey = "Test.ReloadableOptions")]
    public sealed class ReloadableOptions;

    [Configuration("Test:Frozen", DefinitionKey = "Test.FrozenOptions", Kind = ConfigurationKind.Startup)]
    public sealed class OptionsFrozen;

    public sealed class FrozenOptionsConsumer(IOptions<OptionsFrozen> options) : DomainService
    {
        public IOptions<OptionsFrozen> Options { get; } = options;
    }

    public sealed class FrozenSnapshotConsumer(IOptionsSnapshot<OptionsFrozen> options) : DomainService
    {
        public IOptionsSnapshot<OptionsFrozen> Options { get; } = options;
    }

    public sealed class FrozenMonitorConsumer(IOptionsMonitor<OptionsFrozen> options) : DomainService
    {
        public IOptionsMonitor<OptionsFrozen> Options { get; } = options;
    }

    public sealed class ReloadableOptionsConsumer(IOptionsMonitor<ReloadableOptions> options) : DomainService
    {
        public IOptionsMonitor<ReloadableOptions> Options { get; } = options;
    }

    private sealed class TestRequirementLinkResolver(
        Func<string, BuildingBlockRequirementLink?> resolve)
        : IBuildingBlockRequirementLinkResolver
    {
        public ValueTask<BuildingBlockRequirementLink?> ResolveAsync(
            string requirementId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(resolve(requirementId));
        }
    }
}


[ApplicationContract("Approval", OperationIntent.Query)]
public interface IApprovalEndpoint;

[ApplicationContract("Ordering", OperationIntent.Command)]
public interface IOrderingCommandApi
{
    [LocalOnly]
    [BuildingBlockRequirement("ORD-APPROVE")]
    Task<Result> ApproveAsync(ApprovalInput input, CancellationToken cancellationToken);

    Task<Result> RejectAsync(ApprovalInput input, CancellationToken cancellationToken);
}

public sealed record ApprovalInput(int Id);

public sealed class CommandHandlerApprove(BuildingBlockCatalogTests.DependencyDomainService domain)
    : CommandHandler<IOrderingCommandApi>
{
    public BuildingBlockCatalogTests.DependencyDomainService Domain { get; } = domain;

    [BuildingBlockRequirement("ORD-LOCAL-APPROVE")]
    public Task<Result> ApproveAsync(ApprovalInput input, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());
}

public sealed class CommandHandlerReject : CommandHandler<IOrderingCommandApi>
{
    [PublicHttp(ApiHttpMethod.Post, "approval/reject")]
    public Task<Result> RejectAsync(ApprovalInput input, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());
}

public sealed class QueryHandlerGetApproval : QueryHandler
{
    [PublicHttp(ApiHttpMethod.Get, "approval/{id}")]
    public Task<Result<int>> GetApprovalAsync(int id, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success(id));
}

public sealed class ResourceApproval : ResourceService
{
    [QueryOperation, PublicHttp(ApiHttpMethod.Get, "approval/summary/{id}")]
    [BuildingBlockRequirement("ORD-READ")]
    public Task<Result<int>> GetAsync(int id, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success(id));

    [CommandOperation, PublicHttp(ApiHttpMethod.Post, "approval/update")]
    [BuildingBlockRequirement("ORD-WRITE")]
    public Task<Result> UpdateAsync(ApprovalInput input, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());

    [BuildingBlockRequirement("HELPER")]
    public static int Normalize(int id) => id;

    private static int Calculate(int id) => id;
}
