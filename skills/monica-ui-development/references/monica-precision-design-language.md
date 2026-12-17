# Precision Default

`MonicaThemeKind.Default` uses violet for the primary action, cyan for information and muted slate (`--mo-color-role-third`) for a third category such as build evidence. Keep status roles separate from this categorical palette. The [visual language](monica-visual-language.md) owns scale and composition.

## Frame and surfaces

Use the Default blocks in `themes/mo-palette.css`. In light mode a porcelain frame surrounds the page. In dark mode use graphite and layered near-black surfaces. The frame, inset canvas and evidence panels must remain distinguishable without shadows or glow.

| Element | Color source |
| --- | --- |
| Continuous frame | `--mo-color-sidebar` through the shared shell frame roles |
| Content sheet | `--mo-color-background` |
| Evidence and selected navigation | `--mo-color-surface` |
| Scrollbar thumb | Neutral muted text hue with increasing opacity on hover and drag |

Preserve the [shared shell geometry](theme-css-guide.md#shell-layout) in both modes. Keep illustrations in their theme selectors and follow the [gradient policy](monica-visual-language.md#gradient-policy).

## Control shape and interaction

Start at 6px for compact controls, 8px for ordinary controls and compact surfaces, and 12px for major panels and dialogs. Use a circle or pill when the shape communicates purpose. Keep component-specific geometry consistent within each role. Avoid multiplying radii as panels nest.

Use short changes in color, border or shadow to distinguish available actions. Reserve a small transform for deliberate press feedback. Keep [informational cards](theme-css-guide.md#shared-card-surfaces) stationary. Continuous motion should represent progress or changing data and support pause. Under reduced motion show the resulting state immediately.

## Typography and assets

Serve variable Geist (`MoPrecision`) locally for interface and display. Preserve the declared CJK fallback order starting with Microsoft YaHei UI, Microsoft YaHei, PingFang SC and Noto Sans SC. For code use Geist Mono. `MoDefaultMono` shares its Medium face across weights 500–700. Avoid stacking aliases for identical coverage, which can fetch a face twice.

Check [font coverage and licensing](offline-requirements.md), actual fallback glyphs and wrapping before adjusting layout. Compare [Grove](monica-grove-design-language.md) to catch styles that accidentally impose Default's typography or colors across themes.
