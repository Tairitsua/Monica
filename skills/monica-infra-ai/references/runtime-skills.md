# Skills available to chat agents

Reference `Monica.AI` for `AddAISkillSystem()`, chat adapters and file skill settings. The shared `Monica.AI.Skills` package provides `AddSkills()` and `ToolSelection` independently of chat. Both assemblies contribute types under the `Monica.AI.Skills` namespace.

Register `AddAISkillSystem()` inside `builder.AddMonica(...)` so chat agents discover concrete `Skill<TSelf>` classes in the host's type-discovery scope or file-based Agent Skills directories. This registration includes AI, shared skills and XML documentation.

## Register class skills, file skills, and read-only roots

```csharp
builder.AddMonica(monica =>
{
    monica.AddAISkillSystem()
        .AddFileSkills("agent-skills")
        .AddReadOnlyFileAccessRoot("handbook", "docs/handbook", excludedNames: [".git", "drafts"]);
});
```

- **Discovery scope:** keep type discovery restricted to assemblies intended for agent exposure. Class skills stay inactive if their `IsEnabled` is false or any `RequiredModules` are absent, but every discovered class skill is still constructed. A constructor must therefore not require services that only its `RequiredModules` register; tools resolve them from the injected `IServiceProvider` when they run.
- Ripgrep searches, listings and the built-in subprocess runner accept up to 4 MiB of decoded UTF-16 text per output stream before paging. Overflow fails the operation and requests process-tree termination. Narrow the directory or pattern. Never assume a failed script had no side effects.
- **File skills & script execution:** `AddFileSkills(path)` scans up to two levels deep for `SKILL.md` and allows instruction/resource inspection without running scripts. Use `AddFileSkillsWithSubprocessRunner(path)` **only for trusted roots** where local subprocess execution is explicitly authorized.
- **Read-only file access:** requires explicit `AddReadOnlyFileAccessRoot(name, path)` entries (duplicate names fail configuration). Each root exposes files to the agent independently of the Markdown browser. Use a dedicated folder and exclude private entries. `excludedNames` takes literal entry names, matched case-insensitively at any depth for listing, content search and direct reads. Search and listing use `rg` on the host. Use `list-file-roots`, `search-files` and `read-file` to locate a passage and inspect its source. For a separate search backend, expose an application skill or MCP tool.

## Write a class skill in a Core-only project

Use a singleton for the definition. Put operating instructions in `SkillDefinition` and static reference information in a resource. A skill with only a definition is valid. Resolve scoped dependencies inside each tool call.

```csharp
using Monica.Core.Skills;
using Monica.Core.Skills.Annotations;
using Monica.Core.Skills.Models;

public sealed class DispatchSkill : Skill<DispatchSkill>
{
    public override SkillDefinition Definition { get; } = new(
        "dispatch", "Help operators review shipments.",
        "Read the dispatch guide before checking a shipment. Report the last recorded state.");

    [SkillResource(Description = "Shipping state definitions.")]
    public string Guide => "Pending means the carrier has not acknowledged the shipment.";

    [SkillTool(Description = "Explain a carrier status code.")]
    public string Explain(string code) => code == "P" ? "Pending" : "Unknown";
}
```

Use `[SkillTool]` for actions and reads that take arguments. A resource getter or method accepts only injected `IServiceProvider` and `CancellationToken`. Descriptions come from the skill attribute, `DescriptionAttribute` or XML documentation. Set `RequiredModules` for optional modules. Set `IsEnabled` and `DisabledReason` for implementation-level availability. Keep constructor dependencies available even when a module is missing.

With `monica.AddMcp().Publish("support", tools => tools.IncludeSkill<DispatchSkill>())`, the client receives instructions, `skill:///dispatch/guide` and the typed `dispatch_explain` tool. Check the host's discovery scope and [MCP access policy](mcp.md) before connecting.

## Chat execution

A class selected by `UseTools` exposes actions only through the typed native functions. Its instructions and resources remain readable. An excluded method cannot be invoked through `run_skill_script`. Other class and file scripts need individual confirmation in chat. The built-in bounded file reader can run without a prompt. Read Only mode exposes instructions, resources and the bounded reader and omits executable scripts from other skills. See [chat tool access](tool-publication.md#control-chat-tool-access) for native policy.

## Runtime capability gates and storage

- Grant `AI.View` to inspect skills with `AgentCapabilityFacade.GetManagementInfoAsync()`. Skill switches require `AI.Manage`. Enable `monica.AddAI(o => o.EnableCapabilityEditing = true)` with [a managed editor](../../monica-infra-configuration/references/typed-editing.md) to persist skill and MCP gates under `AI:Capabilities` (`Monica.AI.Capabilities`). Pass `CapabilityRevision` from the scoped management snapshot to `SetCatalogEnabledAsync` or `SetEntryEnabledAsync`. Null indicates read-only access. Explicit background commands can omit the revision to patch the latest value. Reapply existing file overrides before enabling tools. See [MCP commands and reload](mcp.md#commands-queries-and-explicit-reload) for MCP-specific permissions and readback.
- **Effective availability:** `AgentCapabilityEntryInfo.IsEnabled` combines `IsBuiltInEnabled`, `IsCatalogEnabled`, `IsEntryEnabled`, and `DisabledReason`. Runtime switches cannot add undiscovered types, mount filesystem roots, or enable script runners.
- For external MCP exposure, select the skill separately from in-process availability. [Tool publication](tool-publication.md) covers shared selectors for `UseTools` and `Publish`. File skills remain local to the AI skill provider.
- The companion UI lives at `/ai/capabilities` (see [AI workbench](ai-workbench.md)).
