# Verify Console appearance

Start with the [theme contract](theme-css-guide.md) and inspect the rendered element, its actual scroll owner and the winning declarations. A screenshot records appearance. Computed values and emitted CSS explain the cause.

## First paint and persistence

Use an isolated context for each initial preference. In browser storage, `mo:theme:data` contains JSON such as `{"themeKind":3,"isDarkMode":true}`. In C# pass `ThemePreference.StorageKey` to `IBrowserStorage`. The numeric identity and the resolved CSS string serve different purposes.

Check a cold deep link, reload and a second tab. Compare the root theme before the interactive connection with its value after restoration. Exercise absent, malformed, out-of-range and inaccessible storage. Follow the system while changing the browser's preferred color scheme, then select an explicit mode and repeat. A system change must preserve `isDarkMode: null`. With the document fixed, stage System in Appearance and switch the browser scheme. Only the samples and preview mark should change mode. Stage both navigation layouts before applying. Verify Cancel, Escape, outside dismissal and Apply.

## Preview and overlay scopes

Test a contrasting preview in each mode. Inspect `--mo-color-accent` and a derived role on the preview itself. If a derived role retains the surrounding color, place its declaration in the same scope as its inputs. A preview should never receive the document theme class.

Check a dialog, menu, notification and tooltip while scrolling, resizing and switching themes. Switch routes in both directions with normal and reduced motion. A collapsed group must remove its links from keyboard navigation as the exit starts. Measure trigger and overlay bounds. Broad card rules that set `position`, `inset`, width or overflow can detach overlays. Keep layout rules on their owner and shared component styling on a stable public hook.

## Text and interaction contrast

Check at least 4.5:1 for ordinary text, including metadata and zero counts, and 3:1 for meaningful icons, focus indicators and control boundaries. Compare inset focus marks with the fill itself. Use `--mo-color-text-muted` for supporting copy. Extra opacity on a count or path also dims its text. Check search matches inside both selected and unselected rows. A secondary accent is a categorical color. Check available zero-count filters, labels, icons, selection, hover, keyboard focus and a held pointer. Retain a visible focus marker and readable labeling when color alone cannot express state. Measure the painted glyph against the composited background, including translucent layers and pseudo-elements. For mutating controls, move the pointer outside before releasing and cancel the draft.

## Containment and fonts

- Keep hidden measurement rails outside both scroll axes. Verify document dimensions and the smallest overflowing child in wide and narrow viewports.
- Let a rounded table container own its corners while the inner table scrolls horizontally. Check keyboard access to the last tab and last column, visible sorting affordances, header boundaries and footer paint.
- Keep decorative textures in identity regions. In a short viewport, sidebar illustrations must yield space to the last destination. Check their network requests from the compiled CSS bundle.
- Inspect actual font requests, line wrapping, clipping and fallback behavior with external access disabled. Confirm the packaged WOFF2, weight range and CJK coverage against the [offline asset contract](offline-requirements.md).
- Check a dense operational view, a different route reusing the same components and both color modes. Recheck after removing temporary probes.
