# Skills available to chat agents

Register `AddAISkillSystem()` inside `builder.AddMonica(...)` so chat agents discover concrete `Skill<TSelf>` classes in the host's type-discovery scope or file-based Agent Skills directories (brings in `AddAI()` and XML documentation).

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

## Runtime capability gates and storage

- Grant `AI.View` to inspect skills with `AgentCapabilityFacade.GetManagementInfoAsync()`. Skill switches require `AI.Manage`. Enable `monica.AddAI(o => o.EnableCapabilityEditing = true)` with [a managed editor](../../monica-infra-configuration/references/typed-editing.md) to persist skill and MCP gates under `AI:Capabilities` (`Monica.AI.Capabilities`). Pass `CapabilityRevision` from the scoped management snapshot to `SetCatalogEnabledAsync`, `SetEntryEnabledAsync` or `SetSkillMcpServerEnabledAsync`. Null indicates read-only access. Explicit background commands can omit the revision to patch the latest value. Reapply existing file overrides before enabling tools. Skill-backed server exposure still changes at the next host startup. See [MCP commands and reload](mcp.md#commands-queries-and-explicit-reload) for MCP-specific permissions and readback.
- **Effective availability:** `AgentCapabilityEntryInfo.IsEnabled` combines `IsBuiltInEnabled`, `IsCatalogEnabled`, `IsEntryEnabled`, and `DisabledReason`. Runtime switches cannot add undiscovered types, mount filesystem roots, or enable script runners.
- For external MCP exposure, select the skill separately from in-process availability. [MCP](mcp.md) covers opt-in, restart and HTTP access.
- The companion UI lives at `/ai/capabilities` (see [AI workbench](ai-workbench.md)).
