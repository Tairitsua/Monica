using Xunit;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.AI.Configuration.Models;
using Monica.AI.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.UIChat.Components;
using Monica.Testing.Localization;

namespace Test.Monica.AI.UI.UIChat.Components;

public sealed class ChatComposerControlsTests : BunitContext
{
    public ChatComposerControlsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./_content/Monica.UI.Primitives/popover.js");
        Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<AIResource>, EchoStringLocalizer<AIResource>>();
        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", true));
    }

    [Fact]
    public void Selector_ShouldShowEffectiveDefaultEffortAndFullModelIdentity()
    {
        var model = new LLMModelInfo { ModelName = "long-exact-model-id", DisplayName = "Friendly model", SupportsReasoning = true, DefaultReasoningLevel = "high", ReasoningLevels = [new AIReasoningLevel { Id = "high", DisplayName = "High", ProviderValue = "high" }] };
        var view = Render<ChatModelSelector>(parameters => parameters.Add(component => component.ModelName, model.ModelName).Add(component => component.ProviderId, "provider").Add(component => component.CurrentModel, model));

        view.Find("button[aria-controls]").GetAttribute("aria-label").Should()
            .Contain("provider / long-exact-model-id").And.Contain("High");
    }

    [Fact]
    public void Selector_WhenReasoningIsExplicitlyUnsupported_ShouldHideEffortEvenWithStaleLevels()
    {
        var model = new LLMModelInfo { ModelName = "fast", SupportsReasoning = false, ReasoningLevels = [new AIReasoningLevel { Id = "high", ProviderValue = "high" }] };
        var view = Render<ChatModelSelector>(parameters => parameters
            .Add(component => component.ProviderId, "provider")
            .Add(component => component.ModelName, model.ModelName)
            .Add(component => component.CurrentModel, model));
        view.Find("button[aria-controls]").GetAttribute("aria-label").Should().Contain("provider / fast").And.NotContain("high");
        view.FindAll("input[type=search]").Should().ContainSingle();
        view.FindAll("button[aria-pressed]").Should().BeEmpty();
    }

    [Fact]
    public async Task Selector_ShouldSearchAcrossProvidersAndEmitOneCompleteSelection()
    {
        List<(string ProviderId, string ModelName)> selections = [];
        var models = new AIProviderInfo[]
        {
            new() { ProviderId = "first", DisplayName = "First provider", ProviderType = "OpenAI", SupportedModels = [new LLMModelInfo { ModelName = "alpha" }] },
            new() { ProviderId = "second", DisplayName = "Second provider", ProviderType = "OpenAI", SupportedModels = [new LLMModelInfo { ModelName = "beta", DisplayName = "Vision beta" }] }
        };
        var view = Render<ChatModelSelector>(parameters => parameters.Add(component => component.Providers, models).Add(component => component.ProviderId, "first").Add(component => component.ModelName, "alpha").Add(component => component.OnModelChanged, value => selections.Add(value)));
        await view.Find("input[type=search]").InputAsync(new ChangeEventArgs { Value = "Vision" });
        var choice = view.FindAll("button[aria-current]:enabled").Should().ContainSingle().Which;
        await choice.ClickAsync(new MouseEventArgs());

        selections.Should().ContainSingle().Which.Should().Be(("second", "beta"));
    }
}
