# Author MoIcon assets and maintain the catalog

The `Icons/` directory in `Monica.UI.Console` owns `MoIcon`, the generated `MoIcons` catalog and the reviewed SVG originals. The public namespace remains `Monica.UI.Icons`. Read the [consumer contract](../../monica-ui-components/references/icons.md) for parameters, accessibility and trusted-input requirements.

## Source and generated ownership

| Repository path | Responsibility |
| --- | --- |
| `src/UI/Monica.UI.Console/Icons/MoIcon.razor` and `.razor.css` | Native SVG markup, parameters, and root presentation. |
| `src/UI/Monica.UI.Console/Icons/MoIcons.g.cs` | Checked-in generated public static string properties; never edit manually. |
| `src/UI/Monica.UI.Console/Icons/Assets/catalog.json` | Explicit public Monica names mapped to reviewed SVG sources. |
| `src/UI/Monica.UI.Console/Icons/Assets/lucide.lock.json` | Pinned package version, source, and verified integrity. |
| `src/UI/Monica.UI.Console/Icons/Assets/Lucide/icons/` and `LICENSE` | Full upstream SVG snapshot and original license notices. |
| `src/UI/Monica.UI.Console/Icons/Assets/Monica/` | Monica-authored SVG originals, including the Shell drawings. |
| `scripts/mo_icons.py` | Explicit import, offline generation, freshness checking, and gallery generation. |
| `.ui-design/moicon/index.html` | Generated local visual review page; not an application route. |

Keep source assets outside `wwwroot`. The package contains the compiled catalog, component styles and notices under `licenses/lucide/`. Original SVGs, catalog and lock inputs, tooling and the preview gallery are build inputs. Consumers render inline SVG without an npm install, provider, DI registration or per-icon request. Product code can supply its own independent assets.

## Add or update a glyph

Run these commands from the Monica repository root; they are repository tools, not scripts installed with this skill:

```text
python scripts/mo_icons.py generate
python scripts/mo_icons.py check
python scripts/mo_icons.py gallery
```

1. Reuse a suitable checked-in Lucide source or add a reviewed Monica SVG original. Preserve imported originals instead of rewriting their geometry or paint in place.
2. Add the intended public name and source to `Assets/catalog.json`. Names describe the Monica-facing concept; upstream aliases do not automatically become public API. Avoid duplicate exports or semantic synonyms without an actual consumer need.
3. Generate `MoIcons.g.cs`, inspect the diff, and run `check`. Commit the source/catalog change and generated output together. Ordinary .NET builds compile the checked-in file and do not invoke an import.
4. Generate the gallery. Inspect glyphs at 16, 18, 20 and 24px in light and dark modes. Check 14px chevrons where used. Inspect optical centering, hit area, keyboard focus and adjacent text in a real host.

To update the upstream snapshot, select a fixed official release explicitly:

```text
python scripts/mo_icons.py import-lucide --version <version>
python scripts/mo_icons.py generate
python scripts/mo_icons.py check
python scripts/mo_icons.py gallery
```

Only `import-lucide` accesses the network. It verifies package integrity before recording the local snapshot and lock information. Review upstream geometry, source removals, selected exports, and original license notices together; retain both ISC and relevant Feather-derived MIT notices from the imported license. Generation and checks use local inputs only.

## SVG and renderer contract

The generator accepts reviewed 24-unit SVG originals and emits body fragments with no outer `<svg>`. Generated public properties return literal strings, avoiding public `const` values copied into consumer assemblies. Do not add a runtime dictionary, provider, string-name resolver, or per-glyph request to render catalog values.

Keep monochrome paint self-contained in the generated wrapping `<g>`: no fill, `currentColor` stroke, rounded joins/caps, and `style="stroke-width:var(--mo-icon-stroke-width,1.5)"`. Lucide geometry is adapted to this shared paint contract during generation; do not claim its upstream 2-unit baseline is identical to Monica's initial 1.5-unit baseline. At small display sizes, simplify or choose clearer geometry when a thinner outline loses meaning.

Raw `MarkupString` descendants lack Blazor scope attributes. Keep root sizing, baseline and display in `MoIcon.razor.css`. Put stroke and fill defaults on the generated group. Prefer inherited `--mo-icon-size` or `Size` for a child glyph. A parent stylesheet can reach its rendered root from a scoped HTML ancestor using `::deep`.

Reject unsupported elements/attributes, unexpected coordinate systems, IDs, external references, executable content, embedded HTML, and event handlers before emitting markup. Generation validates trusted source assets; it is not an upload sanitizer. Keep label encoding and the fixed view box, focusability, and accessibility semantics owned by the component even when callers supply additional attributes.

Shell and module icons use this shared catalog; do not recreate `ShellIcons`, duplicate glyph markup in a component, or introduce new Material catalog references in Monica-owned production code. `Shared/Components/Branding/MonicaIcon.razor` remains a distinct theme-aware brand drawing with its own view box.

## Integrate a glyph

Choose an entry by meaning. Keep checked, unchecked, mixed, playing, paused, stopped, success and failure states distinguishable. The control owns its accessible name, keyboard behavior, disabled state, semantic color and hit area.

```razor
<button type="button" class="mo-icon-button" aria-label="@L["List:Search"]" @onclick="Search">
    <MoIcon Icon="@MoIcons.Search" />
</button>
```

Use `Label` on a meaningful standalone image. A button's decorative child remains unlabelled. Preserve localized tooltips, hooks and conditional rendering. Confirm that focus stays on the control, SVG children inherit color and the actual glyph size fits small and large variants. Check popup, disabled and selected states in the browser.

Use the focused generator checks in `scripts/test_mo_icons.py` for deterministic output, invalid input, duplicate names, stale generation, and source-contract behavior. Follow the normal repository gate and skill validators for implementation/guidance changes. UI rendering tests require an explicit user request; use browser smoke checks for this component and its actual consumers.
