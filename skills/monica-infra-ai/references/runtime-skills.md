# Skills available to chat agents

Register `AddAISkillSystem()` inside `builder.AddMonica(...)` so chat agents discover concrete `Skill<TSelf>` classes in the host's type-discovery scope or file-based Agent Skills directories (brings in `AddAI()` and XML documentation).

## Register class skills, file skills, and read-only roots

```csharp
builder.AddMonica(monica =>
{
    monica.AddAISkillSystem()
        .AddFileSkills("agent-skills")
        .AddReadOnlyFileAccessRoot("handbook", "docs/handbook");
});
```

- **Discovery scope:** keep type discovery restricted to assemblies intended for agent exposure. Class skills stay inactive if their `IsEnabled` is false or any `RequiredModules` are absent, but every discovered class skill is still constructed. A constructor must therefore not require services that only its `RequiredModules` register; tools resolve them from the injected `IServiceProvider` when they run.
- **File skills & script execution:** `AddFileSkills(path)` scans up to two levels deep for `SKILL.md` and allows instruction/resource inspection without running scripts. Use `AddFileSkillsWithSubprocessRunner(path)` **only for trusted roots** where local subprocess execution is explicitly authorized.
- **Read-only file access:** requires explicit `AddReadOnlyFileAccessRoot(name, path)` entries (duplicate names fail configuration).

## Runtime capability gates and storage

- `AgentCapabilityFacade.GetManagementInfoAsync()` queries registered skills/MCP entries. Catalog (`SetCatalogEnabledAsync`) and entry (`SetEntryEnabledAsync`) commands return `Task<Result>` and persist only toggles in `<ModuleAIOption.StorageRootPath>/capabilities.json` (default `monica_data/ai/capabilities.json`; set an absolute storage root in production). See [MCP commands and reload](mcp.md#commands-queries-and-explicit-reload) for the separate readback contract.
- **Effective availability:** `AgentCapabilityEntryInfo.IsEnabled` combines `IsBuiltInEnabled`, `IsCatalogEnabled`, `IsEntryEnabled`, and `DisabledReason`. Runtime switches cannot add undiscovered types, mount filesystem roots, or enable script runners.
- **Skill-backed MCP exposure:** all skills declaring an MCP server definition (including knowledge-base lookup and RAG knowledge) are disabled for external MCP exposure by default; `EnabledByDefault` has been removed. `SetSkillMcpServerEnabledAsync(...)` explicitly opts in or out separately from in-process chat-agent availability and takes effect only at the next host startup, for skills whose required modules are loaded. Configure explicit HTTP authorization when exposing HTTP skills (see [MCP](mcp.md)).
- The companion UI lives at `/ai/capabilities` (see [AI workbench](ai-workbench.md)).
