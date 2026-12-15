using System.ComponentModel;
using AwesomeAssertions;
using Monica.BuildingBlocks.Annotations;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Events;
using Monica.Modules;
using Monica.ApplicationModel.Annotations;
using Monica.BuildingBlocks.Facades;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.BuildingBlocks.Facades;

public sealed class BuildingBlocksFacadeTests
{
    [Fact]
    public async Task GetDomainEvents_WhenDisplayTitleDiffers_ShouldRetainFullTypeIdentity()
    {
        await using var application = await new FacadeScenarioFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<BuildingBlocksFacade>();
        var descriptors = await facade.GetDomainEventsAsync();
        descriptors.Status.Should().Be(ResultStatus.Ok);
        var descriptor = descriptors.Data!.Single(item => item.Info.Key == typeof(EventFriendlyDispatch).FullName);
        descriptor.Info.Title.Should().Be("Friendly dispatch label");
        descriptor.EventKey.Should().Be(typeof(EventFriendlyDispatch).FullName);
    }

    [Fact]
    public async Task GetDomainEvents_WhenRecordRequiresConstructorArguments_ShouldRetainDescriptorWithoutSample()
    {
        await using var application = await new FacadeScenarioFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<BuildingBlocksFacade>().GetDomainEventsAsync();

        result.Status.Should().Be(ResultStatus.Ok);
        result.Data!.Single(item => item.EventKey == typeof(EventParameterized).FullName).Structure.Should().BeNull();
        result.Data!.Single(item => item.EventKey == typeof(EventFriendlyDispatch).FullName).Structure.Should().NotBeNull();
    }

    [Fact]
    public async Task GetEnumReference_WhenTypesAndValuesShareNamesOrNumbers_ShouldRetainEachDeclaredIdentity()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new FacadeScenarioFactory().CreateAsync(cancellationToken: cancellationToken);
        await using var scope = application.CreateScope(cancellationToken);

        var result = await scope.Resolve<BuildingBlocksFacade>().GetEnumReferenceAsync(cancellationToken);

        result.Status.Should().Be(ResultStatus.Ok);
        var assembly = result.Data!.Assemblies.Single(item => item.Identity == typeof(First.QueueState).Assembly.FullName);
        assembly.Enums.Where(item => item.Name == nameof(First.QueueState)).Select(item => item.FullName)
            .Should().BeEquivalentTo([typeof(First.QueueState).FullName, typeof(Second.QueueState).FullName]);
        assembly.Enums.Should().NotContain(item => item.FullName == typeof(HiddenState).FullName);
        var members = assembly.Enums.Single(item => item.FullName == typeof(First.QueueState).FullName).Members;
        members.Select(item => (item.Name, item.Position)).Should().Equal(("Running", 0), ("Ready", 1), ("Alias", 2));
        members[0].Description.Should().Be("In progress.");
        members[0].LocalizedDescriptions["en"].Should().Be("Executing.");
        members[0].LocalizedDescriptions["zh-CN"].Should().Be("正在执行。");
        members[1].Description.Should().BeNull();
        members[2].Description.Should().Be("Alias documentation.");
    }

    public static class First
    {
        public enum QueueState : ulong
        {
            [Description("In progress."), EnumMemberDescription("en", "Executing."), EnumMemberDescription("zh-CN", "正在执行。")]
            Running = ulong.MaxValue,
            Ready = 1,
            [Description("Alias documentation.")]
            Alias = Ready
        }
    }

    public static class Second
    {
        public enum QueueState { Waiting }
    }

    private enum HiddenState { Hidden }

    public sealed record EventParameterized(string Value) : IDomainEvent;

    [BuildingBlockMetadata("Friendly dispatch label")]
    public sealed class EventFriendlyDispatch : IDomainEvent
    {
        public string Value { get; set; } = string.Empty;
    }

    private sealed class FacadeScenarioFactory
        : MonicaTestApplicationFactory<EventFriendlyDispatch>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.BuildingBlocks");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.AddAuthorization(auth => auth.For(BuildingBlocksPermissions.View).AllowAnonymous());
            builder.AddBuildingBlocks();
        }
    }
}
