using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class NavigationRouteMatcherTests
{
    [Fact]
    public void FindActiveItem_WhenRoutesOverlap_ShouldSelectMostSpecificRegisteredDestination()
    {
        var registry = TestPagePermissions.Registry();
        ConsoleCategories.Register(registry);
        registry.AddPage<TestPage>(new()
        {
            Title = UIRegistryText.Literal("Overview"),
            Navigation =
            [
                new(BuiltInNavigationCategoryIds.Uncategorized) { Route = "workbench" },
                new(BuiltInNavigationCategoryIds.Uncategorized) { Route = "workbench/modules", Title = UIRegistryText.Literal("Modules") },
                new(BuiltInNavigationCategoryIds.Uncategorized) { Route = "workbench-preview", Title = UIRegistryText.Literal("Preview") }
            ]
        });
        registry.Seal();

        var active = NavigationRouteMatcher.FindActiveItem("WORKBENCH/modules/details?module=one#summary", registry.GetNavItems());

        active.Should().NotBeNull();
        active!.Href.Should().Be("/workbench/modules");
        NavigationRouteMatcher.FindActiveItem("unregistered", registry.GetNavItems()).Should().BeNull();
    }

    [Theory]
    [InlineData("gacha-pool", "gacha-pool")]
    [InlineData("GACHA-POOL", "/gacha-pool/")]
    [InlineData("gacha-pool/history", "gacha-pool")]
    [InlineData("gacha-pool?tab=overview", "gacha-pool")]
    [InlineData("gacha-pool#details", "gacha-pool")]
    [InlineData("", "")]
    public void IsActive_WhenDestinationOwnsCurrentRoute_ShouldReturnTrue(
        string currentRoute,
        string destination)
    {
        NavigationRouteMatcher.IsActive(currentRoute, destination).Should().BeTrue();
    }

    [Theory]
    [InlineData("gacha-pool-preview", "gacha-pool")]
    [InlineData("other/gacha-pool", "gacha-pool")]
    [InlineData("", "gacha-pool")]
    [InlineData("gacha-pool", "")]
    public void IsActive_WhenDestinationDoesNotOwnCurrentRoute_ShouldReturnFalse(
        string currentRoute,
        string destination)
    {
        NavigationRouteMatcher.IsActive(currentRoute, destination).Should().BeFalse();
    }

    [Route("/workbench")]
    [Route("/workbench/modules")]
    [Route("/workbench-preview")]
    private sealed class TestPage : ComponentBase;
}
