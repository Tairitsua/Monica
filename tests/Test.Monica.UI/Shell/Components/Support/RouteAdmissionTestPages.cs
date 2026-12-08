using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Monica.UI.Hosting;

namespace Test.Monica.UI.Shell.Components.Support;

[Route(ROUTE)]
[Route("/route-admission/alias/{Name}")]
[Layout(typeof(BodyLayout))]
public sealed class RegisteredTestPage : ComponentBase
{
    public const string ROUTE = "/route-admission/registered";
    public const string MARKER = "registered-module-page";

    [Inject] public RouteInstantiationTracker Tracker { get; set; } = null!;
    [Parameter] public string? Name { get; set; }

    protected override void OnInitialized() => Tracker.RegisteredPageInitializations++;

    protected override void BuildRenderTree(RenderTreeBuilder builder) =>
        builder.AddContent(0, $"{MARKER}:{Name}");
}

[Route(ROUTE)]
[Layout(typeof(BodyLayout))]
public sealed class UnregisteredTestPage : ComponentBase
{
    public const string ROUTE = "/route-admission/unregistered";
    public const string MARKER = "unregistered-module-page";

    [Inject] public RouteInstantiationTracker Tracker { get; set; } = null!;

    protected override void OnInitialized() => Tracker.UnregisteredPageInitializations++;

    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, MARKER);
}

public sealed class RouteInstantiationTracker
{
    public int ProtectedPageInitializations { get; set; }
    public int RegisteredPageInitializations { get; set; }
    public int UnregisteredPageInitializations { get; set; }
}
