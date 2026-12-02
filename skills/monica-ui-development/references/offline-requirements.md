# Offline/Intranet Requirements for Monica UI

All Monica UI modules and components must work completely offline in corporate intranets and air-gapped networks.

## Core Requirements

- **No external CDNs:** Never reference Google Fonts, Adobe Fonts, jsDelivr, cdnjs, or any remote URL in HTML, Razor, CSS (`@import`), or JS. Every stylesheet, script, image, font, and icon must be served locally (e.g., `_content/Monica.UI/...`).
- **WOFF2 runtime fonts only:** Store all shipped runtime web fonts as `.woff2` under `wwwroot/fonts/` and reference them with local `@font-face` rules. Never commit source `.ttf`/`.otf`/`.woff` files into UI packages; keep source fonts in ignored local caches such as `.tmp/monica-ui-font-sources/` (or pass via `--source-font`).
- **Explicit offline fallback stacks:** Always declare sensible local/system fallbacks in font stacks (`body`, display, monospace, and CJK fallbacks) so text stays readable if a glyph falls outside a font's coverage.

## Font Management and Provenance

### Font Downloader Tool (`scripts/font_downloader.py`)

Requires Python 3.6+ and `requests`. Downloads WOFF2 shards and writes a companion local `font-faces.css` manifest preserving `font-style`, `font-display`, `font-weight` (including variable ranges like `100 700`), and `unicode-range` descriptors:

```bash
python scripts/font_downloader.py "https://fonts.googleapis.com/css2?family=Roboto:wght@400;500;700&display=swap" --subsets latin,latin-ext -o ./fonts
python scripts/font_downloader.py "CSS_URL" --weights 400,500,600 --manifest theme-font-faces.css
python scripts/font_downloader.py --download-all
```

Google Fonts CSS often splits one family/weight across multiple unicode-range shards. Keep the generated manifest beside its shards (or update relative URLs together), verify glyph coverage before committing, and never rename a single shard as if it were the complete family.

### Shared font coverage, licensing, and redistribution

- **Complete pinned sources for shared families:** Prefer full conversion from a pinned official source over ad-hoc page subsets so localized Latin/CJK text does not silently fall back. Validate decoded `cmap` coverage (printable ASCII + intended Latin/CJK), glyph metrics, and variation axes against the pinned source—never advertise a variable weight range on a static font.
- **Shared assets in `mo-fonts.css`:** `mo-fonts.css` shares complete variable assets for Playfair-derived editorial headings, Noto Serif SC (single full-source asset shared across aliases/weights), Nunito, and Roboto (retaining its width axis at normal stretch `100`). Do not load unreferenced fonts.
- **Provenance and licensing:** Keep original licenses under `wwwroot/fonts/licenses/` and record source URL, immutable commit, source/output SHA-256, conversion tool versions, coverage, axes, and naming changes in `wwwroot/fonts/font-provenance.json`. When a license reserves the font name, conservatively rename derivative internal name records (family, full, unique, PostScript, preferred/WWS, variation prefixes) while preserving copyright/license records.
- **Two-part verification:** Verify decoded `cmap`/metrics offline against the pinned source, and verify local network requests, realized glyph ownership, wrapping, and cold/warm load behavior in the browser.

### Font Subsetting Workflow

For large specialized display fonts (such as `Komi-ZCOOL-QingKe-HuangYou.woff2`), keep the source TTF/OTF in `.tmp/monica-ui-font-sources/` and manage the committed WOFF2 subset with `scripts/subset_ui_font.py`:

```bash
# Generate or refresh the WOFF2 subset from top-level Monica*/Localization/**/*.json (excluding test projects)
python scripts/subset_ui_font.py --mode generate

# Verify the committed subset stays current after localization edits
python scripts/subset_ui_font.py --mode check
```

Pass `--source-font <path>` for custom source locations and `--extra-text` / `--extra-text-file` for text outside localization JSON. See [repository tooling](repository-tooling.md) for detached-skill flags.

## Local SVG Icons

`MoIcons` and MudBlazor Material SVG constants compile as local inline SVG fragments with zero external requests or icon fonts. Use [MoIcon authoring](moicon-authoring.md) for catalog updates and offline Lucide snapshot imports, and the [icon consumer contract](../../monica-ui-components/references/icons.md) for rendering and MudBlazor control slots. Any application choosing a font-based icon family must bundle and license that font locally.

## Offline Verification Checklist

- Confirm zero `https://` asset URLs in `wwwroot/**/*.css`, `*.razor`, `*.html`, and `*.js`, and zero runtime `.ttf`/`.otf`/`.woff` files under `*/wwwroot/fonts/`.
- Confirm WOFF2 subsets pass `subset_ui_font.py --mode check`, shared fonts preserve pinned `cmap`/metrics/axes, licenses live in `wwwroot/fonts/licenses/`, and `font-provenance.json` is up to date.
- Verify in browser DevTools Network tab (cache disabled, offline or external requests blocked) that every CSS, JS, image, icon, and font loads locally with zero failed external requests and expected rendered glyphs.
