# Grove

Select `MonicaThemeKind.Grove` in Appearance or through the host's first-visit configuration. Keep Grove-specific values in the `grove-light` and `grove-dark` blocks of `themes/mo-palette.css` and treatments in `themes/mo-theme-grove.css`. Use the [shared shell](theme-css-guide.md#shell-layout) in either navigation layout.

## Surface and color roles

Use a warm stone canvas, light ordinary surfaces, a distinct navigation context and forest accents for selection and focus. Give identity surfaces the inverse forest role. Dark mode uses layered green-black surfaces and a lighter primary accent. Preserve the separate status and information roles in both modes.

Keep botanical details and the leaf accent within the theme-owned mark or identity region. Check contextual labels against their own background, including the temporary panel and nested groups. Verify the [scoped Appearance preview](theme-authoring-pitfalls.md#preview-and-overlay-scopes) independently of the active document.

## Typography and identity

| Role | Local faces |
| --- | --- |
| Interface, navigation, controls and dense records | IBM Plex Sans with the configured CJK fallbacks |
| Editorial headings | Playfair Display and Noto Serif SC |
| Diagnostic text | Geist Mono |

Keep supporting titles and table headers in the interface family. Verify actual glyphs and [offline delivery](offline-requirements.md), especially mixed-language headings. Compare both modes against the [shared type scale](monica-visual-language.md#scale-tiers) and inspect changes to line breaks, density and the separation between working surfaces.
