# Localize a Monica UI feature

## Register a resource

Place a marker under the owning project's `Localization/` directory. For example, `src/Hosting/Monica.StateStore.UI/Localization/StateStoreResource.cs` declares the marker for StateStore.

```csharp
using Monica.Core.Localization.Abstractions;

namespace Monica.StateStore.UI.Localization;

public class StateStoreResource : ILocalizationResource { }
```

Create `Localization/StateStoreResource/zh-CN.json` and `Localization/StateStoreResource/en-US.json` with matching keys and placeholders. Embed both in the Razor project.

```xml
<ItemGroup>
  <EmbeddedResource Include="Localization\**\*.json" />
</ItemGroup>
```

Choose the registration by owner.

- **Product.** In `builder.AddMonica(...)`, call `monica.AddLocalization(options => options.AddResource<ProductResource>())` using the presentation project's marker. The host can also discover markers in assemblies included in its business-type scan. Ordinary pages need no module or navigation entry.
- **Reusable module.** Contribute the resource in `Describe(ModuleDescriptor module)` so direct and transitive inclusion work even when the host omits the package from its type scan.

```csharp
module.Require<ModuleLocalization, ModuleLocalizationOption>(
    static options => options.AddResource<StateStoreResource>());
```

`ModuleLocalization` combines explicit and discovered markers. The localizer loads embedded JSON by `{MarkerNamespace}.{MarkerName}.{Culture}.json`. For the example, the English manifest name is `Monica.StateStore.UI.Localization.StateStoreResource.en-US.json`.

## Localize component text

Use nested JSON and PascalCase segments. The marker identifies the module, so start the key with the feature or component. For example, this excerpt from the English resource declares a complete message with one argument.

```json
{
  "Workbench": {
    "CompleteFinding": "The returned window contains all {0} matching keys."
  }
}
```

Import `Microsoft.Extensions.Localization` and the marker's namespace in `_Imports.razor`. Inject the typed localizer and pass the count as an argument so translators can position it within the sentence.

```razor
@inject IStringLocalizer<StateStoreResource> L

<p>@L["Workbench:CompleteFinding", Count]</p>

@code {
    [Parameter] public int Count { get; set; }
}
```

Inject `IStringLocalizer<TResource>` into DI-created services as well. For a helper or view model, pass a localizer or delegate formatting to a service. Keep localization host-scoped. Do not use static or ambient localization access. Resolve `ILocalizationCatalog` from the current host only when the marker must be selected dynamically.

## Localize Console navigation

Contribute page text inside the module's `ModuleUIConsoleOption.ConfigureNavigation` callback. The following excerpt assumes the module has registered `StateStoreResource` and declared `StateStorePermissions.View`. Import `Monica.Modules`, `Monica.UI.Shell.Models`, `Monica.UI.Icons` and the module's page and resource namespaces.

```csharp
var category = registry.RegisterLocalizedCategory<StateStoreResource>(
    "Monica.StateStore", "Navigation:Category", 20,
    parentId: BuiltInNavigationCategoryIds.Debug,
    icon: MoIcons.Database);

registry.AddPage<UIStateStoreDashboardPage>(new()
{
    Title = UIRegistryText.Localized<StateStoreResource>("Pages:StateStoreManage:Title"),
    RequiredPermissions = [StateStorePermissions.View],
    Navigation = [new(category, MoIcons.Database, 20)]
});
```

Use `BuiltInNavigationCategoryIds` for a shared category or register a module-owned category once and reuse its returned ID. IDs are case-insensitive and stable across locales. Qualify independent packages' IDs by publisher. Set order explicitly. Use `UIRegistryText.Localized<TResource>(key)` for descriptions and navigation overrides as well. For aliases and destinations see `$monica-infra-ui` → `references/shell-and-access.md#contribute-module-navigation-and-routes`.

## Diagnose translation failures

Run the [strict validator](../SKILL.md#validate-changes) after correcting the issue. It checks each key within its resource and culture. A matching key under a different marker cannot supply a missing translation.

| Symptom | Check |
| --- | --- |
| A key appears literally | Check the injected marker, exact colon-separated path, both JSON files, registration and embedded manifest name. Rebuild after changing embedded resources. |
| Navigation text is missing or startup rejects a marker | Check the category, page and each override in their declared resources. The validator expects an explicit `AddResource<TResource>()` in the project contributing navigation. |
| A placeholder appears literally | Supply every argument in the localizer indexer. Check the placeholder indices in both languages. |
| A key is unused or ambiguous | Trace literal and interpolated uses before removing the key from both files. A typed localizer disambiguates indirect C# literals that could also be configuration paths. Use colon-separated paths for new keys even where existing segments contain dots. |
| Discovery reports no resources or unexpected duplicates | Check the selected root and project-level `Localization/<Marker>/` directories. Strict mode treats discovery warnings and unused keys as failures. |

The root must contain a `.csproj`, `.slnx` or `.sln` file. Discovery skips generated and scratch directories including `.evidence`, `.tmp` and `.pending` below that root. Under `.ui-design`, archived `evidence` and `oracles-*/source` trees are excluded while live bridge projects remain in scope. To check an archived project, select its own directory with `--root`.
