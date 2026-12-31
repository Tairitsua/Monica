using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills;
using Monica.AI.UI.Shared.Support;
using static Monica.AI.UI.AgentCapabilities.State.AgentCapabilityPresentation;

namespace Monica.AI.UI.Pages;

/// <summary>Manages runtime skills, their dependencies and host publication links.</summary>
public partial class SkillManagePage
{
    private protected override AgentCapabilityKind Kind => AgentCapabilityKind.Skill;
    [Inject] private AIWorkspacePublications Publications { get; set; } = null!;
    private ILookup<string, (string Service, int Count)>? _published;
    private bool? _sourcesExpanded;
    private readonly Dictionary<string, ElementReference> _buttons = [];

    private AgentCapabilityEntryInfo[] VisibleEntries => State.Entries.Where(entry =>
        MatchesQuery(entry) && (Availability is null || Standing(entry) == Availability)
        && (Source is null || Same(Source, entry.SourceKind?.ToString()))).ToArray();

    private void SelectSource(ChangeEventArgs e) => NavigationManager.NavigateTo(Route(("source", Normalize(e.Value))), replace: true);
    private async Task MoveSkill(KeyboardEventArgs args, AgentCapabilityEntryInfo entry, AgentCapabilityEntryInfo[] displayed)
    {
        if (args.Key is not ("ArrowUp" or "ArrowDown" or "Home" or "End")) return;
        var i = Array.IndexOf(displayed, entry);
        var next = args.Key switch { "ArrowUp" => i - 1, "ArrowDown" => i + 1, "Home" => 0, "End" => displayed.Length - 1, _ => i };
        if (next == i || next < 0 || next >= displayed.Length) return;
        var choice = displayed[next];
        await _buttons[choice.Key].FocusAsync();
        Select(choice);
    }

    private static int IssueCount(IEnumerable<AgentCapabilityFileSkillSourceStatusInfo> sources) => sources.Sum(source =>
        source.Issues.Count + source.Paths.Sum(path => Math.Max(path.Exists ? 0 : 1, path.Issues.Count)));

    private protected override async Task LoadCatalogAsync(bool reload)
    {
        await base.LoadCatalogAsync(reload);
        if (State.Management is not { } snapshot || Lifetime.IsRetired) return;
        try
        {
            await Lifetime.RunAsync(async ct =>
            {
                var manifests = await Publications.ReadAsync(snapshot, ct);
                if (State.Management != snapshot || ct.IsCancellationRequested) return;
                _published = manifests.SelectMany(pair => pair.Value.Entries
                        .Where(item => item.Origin == ToolOrigin.Skill && item.Disposition == ToolDisposition.Published)
                        .GroupBy(item => item.Owner, StringComparer.OrdinalIgnoreCase)
                        .Select(group => (Skill: group.Key, Service: pair.Key, Count: group.Count())))
                    .ToLookup(row => row.Skill, row => (row.Service, row.Count), StringComparer.OrdinalIgnoreCase);
            });
        }
        catch (OperationCanceledException) when (Lifetime.IsRetired) { }
    }
}
