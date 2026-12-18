using System.Globalization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.EventBus.UI.Localization;
using Monica.EventBus.UI.Facades;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.UI.EventBus.Modules;

/// <summary>
/// Verifies subscription inspection and control through the workbench facade.
/// </summary>
public sealed class ModuleEventBusUITests
{
    private const string TOPIC_NAME = "eventbus-ui.facade";

    [Fact]
    public async Task AddEventBusUI_WhenSubscribed_ShouldExposeReadsAndControlTheExactSubscription()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new EventBusUITestApplicationFactory().CreateAsync(
            cancellationToken: cancellationToken);
        await using var scope = application.CreateScope(cancellationToken);
        var bus = scope.Resolve<ILocalEventBus>();
        await using var subscription = await bus.SubscribeAsync<WorkbenchEvent>(
            static (_, _) => Task.CompletedTask, TOPIC_NAME);
        var facade = scope.Resolve<EventBusFacade>();
        var list = await facade.GetAllSubscriptionsAsync();
        list.Status.Should().Be(ResultStatus.Ok);
        list.Message.Should().BeNullOrEmpty();
        var row = list.Data.Should().ContainSingle().Which;
        row.SubscriptionId.Should().Be(subscription.Id.ToString());
        row.EventType.Should().Be($"{typeof(ModuleEventBusUITests).FullName}.{nameof(WorkbenchEvent)}");
        row.TopicName.Should().Be(TOPIC_NAME);
        row.ServiceKey.Should().BeNull();
        row.Scope.Should().Be(EventSubscriptionScope.Local);
        row.State.Should().Be(EventSubscriptionState.Active);
        row.IsActionHandler.Should().BeTrue();
        row.TopicStatus.Should().BeNull();

        var detail = await facade.GetSubscriptionByIdAsync(subscription.Id);
        detail.Data.Should().NotBeNull();
        detail.Data!.SubscriptionId.Should().Be(row.SubscriptionId);
        detail.Data.TopicName.Should().Be(TOPIC_NAME);

        var statistics = await facade.GetStatisticsAsync();
        statistics.Data.Should().NotBeNull();
        statistics.Data!.TotalSubscriptions.Should().Be(1);
        statistics.Data.ActiveSubscriptions.Should().Be(1);
        statistics.Data.LocalSubscriptions.Should().Be(1);
        statistics.Data.DistributedSubscriptions.Should().Be(0);
        statistics.Data.ActionHandlerCount.Should().Be(1);

        var topicStatuses = await facade.GetAllTopicStatusesAsync();
        topicStatuses.Data.Should().BeEmpty();

        (await facade.DeactivateSubscriptionAsync(subscription.Id)).Status.Should().Be(ResultStatus.Ok);
        bus.Subscriptions.GetById(subscription.Id)!.State.Should().Be(EventSubscriptionState.Inactive);
        (await facade.ActivateSubscriptionAsync(subscription.Id)).Status.Should().Be(ResultStatus.Ok);
        bus.Subscriptions.GetById(subscription.Id)!.State.Should().Be(EventSubscriptionState.Active);
        (await facade.UnsubscribeAsync(subscription.Id)).Status.Should().Be(ResultStatus.Ok);
        bus.Subscriptions.GetById(subscription.Id).Should().BeNull();
        var remaining = await facade.GetAllSubscriptionsAsync();
        remaining.Data.Should().BeEmpty();
    }

    [Fact]
    public async Task AddEventBusUI_WhenLifecycleIdDoesNotExist_ShouldRejectCommandsWithoutChangingRegistry()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new EventBusUITestApplicationFactory().CreateAsync(
            cancellationToken: cancellationToken);
        await using var scope = application.CreateScope(cancellationToken);
        var facade = scope.Resolve<EventBusFacade>();
        var expectedMessage = GetEnglishMissingSubscriptionMessage(application);
        var missing = EventSubscriptionId.NewId();

        foreach (var result in new[]
                 {
                     await facade.ActivateSubscriptionAsync(missing),
                     await facade.DeactivateSubscriptionAsync(missing),
                     await facade.UnsubscribeAsync(missing)
                 })
        {
            result.Status.Should().Be(ResultStatus.BadRequest);
            result.Message.Should().Be(expectedMessage);
        }

        (await facade.GetAllSubscriptionsAsync()).Data.Should().BeEmpty();
    }

    private static string GetEnglishMissingSubscriptionMessage(MonicaTestApplication application)
    {
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            return application.Services.GetRequiredService<IStringLocalizer<EventBusResource>>()
                ["Services:Common:SubscriptionNotFound"].Value;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private sealed class WorkbenchEvent;

    private sealed class EventBusUITestApplicationFactory : MonicaTestApplicationFactory<ModuleEventBusUI>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.ApplicationName = typeof(ModuleEventBusUI).Assembly.GetName().Name!;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(EventBusPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.AddLocalization(options => options.DefaultCulture = "en-US");
            builder.AddEventBus(options => options.DisableAutoDiscovery = true).UseNoOpDistributedEventBus();
            builder.AddEventBusUI();
        }
    }
}
