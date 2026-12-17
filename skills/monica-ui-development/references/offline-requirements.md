# Offline/Intranet Requirements for Monica UI

All Monica UI modules and components must work completely offline in corporate intranets and air-gapped networks.

## Core Requirements

- **No external CDNs:** Never reference Google Fonts, Adobe Fonts, jsDelivr, cdnjs, or any remote URL in HTML, Razor, CSS (`@import`), or JS. Every stylesheet, script, image, font, and icon must be served locally (e.g., `_content/Monica.UI.Console/...`).
- **WOFF2 runtime fonts only:** Store all shipped runtime web fonts as `.woff2` under `wwwroot/fonts/` and reference them with local `@font-face` rules. Never commit source `.ttf`/`.otf`/`.woff` files into UI packages; keep source fonts in ignored local caches such as `.tmp/monica-ui-font-sources/` (or pass via `--source-font`).
- **Explicit offline fallback stacks:** Always declare sensible local/system fallbacks in font stacks (`body`, display, monospace, and CJK fallbacks) so text stays readable if a glyph falls outside a font's coverage.

## Font Management and Provenance

Run the font commands below from the root of the Monica checkout.

### Font Downloader Tool

Requires Python 3.6+ and `requests`. Evaluates one candidate family from its Google Fonts CSS URL by downloading its WOFF2 shards and writing a companion local `font-faces.css` manifest preserving `font-style`, `font-display`, `font-weight` (including variable ranges like `100 700`), and `unicode-range` descriptors:

```bash
python skills/monica-ui-development/scripts/font_downloader.py "https://fonts.googleapis.com/css2?family=Roboto:wght@400;500;700&display=swap" --subsets latin,latin-ext -o ./fonts
python skills/monica-ui-development/scripts/font_downloader.py "CSS_URL" --weights 400,500,600 --manifest theme-font-faces.css
```

Google Fonts CSS often splits one family/weight across multiple unicode-range shards. Keep the generated manifest beside its shards (or update relative URLs together), verify glyph coverage before committing, and never rename a single shard as if it were the complete family. Shipped fonts come from the pinned-source conversions recorded in `font-provenance.json`, not from this tool: download into a scratch directory and keep unreferenced shards out of `wwwroot/fonts/`.

### Shared font coverage, licensing, and redistribution

- **Pinned sources for shared families:** Convert Latin shared families completely from a pinned official source. CJK families are too large to ship complete, so they follow the GB2312 subset contract below instead of ad-hoc page subsets. For every asset validate decoded `cmap` coverage (printable ASCII + intended Latin/CJK), glyph metrics, and variation axes against the pinned source—never advertise a variable weight range on a static font.
- **Shared assets in `mo-fonts.css`:** `mo-fonts.css` shares complete variable assets for Playfair-derived editorial headings, Nunito, and Roboto (retaining its width axis at normal stretch `100`), plus the single GB2312 Noto Serif SC subset shared across aliases and weights. Do not load unreferenced fonts.
- **Redistributable licenses only:** Bundle a font only when its license lets Monica redistribute it inside the public repository and the NuGet package. OFL fonts qualify; trial, personal-use, and per-domain or per-seat commercial licenses do not. Record the upstream source and license of every bundled family, including fonts vendored with a theme.
- **Provenance and licensing:** Keep original licenses under `wwwroot/fonts/licenses/` and record source URL, immutable commit, source/output SHA-256, conversion tool versions, coverage, axes, and naming changes in `wwwroot/fonts/font-provenance.json`. When a license reserves the font name, conservatively rename derivative internal name records (family, full, unique, PostScript, preferred/WWS, variation prefixes) while preserving copyright/license records.
- **Two-part verification:** Verify decoded `cmap`/metrics offline against the pinned source, and verify local network requests, realized glyph ownership, wrapping, and cold/warm load behavior in the browser.

### Font Subsetting Workflow

The three CJK fonts are Monica's only subsets, and all keep one character set from `skills/monica-ui-development/scripts/subset_ui_font.py --charset gb2312`: every character GB2312 encodes, the common punctuation and symbol ranges in `GB2312_EXTRA_RANGES`, and every character in `src/*/Monica*/Localization/**/*.json` (excluding test projects). It covers all localized UI text and common Simplified Chinese data, stays byte-identical when localization edits use GB2312 characters only, and lets anything else fall back to the declared system stack.

Cache the pinned sources recorded in `font-provenance.json` under `.tmp/monica-ui-font-sources/` and regenerate each subset when its source or contract changes:

```bash
# Komi-ZCOOL-QingKe-HuangYou.woff2 (default source and target)
python skills/monica-ui-development/scripts/subset_ui_font.py --mode generate --charset gb2312

# Xiaolai-Regular.woff2
python skills/monica-ui-development/scripts/subset_ui_font.py --mode generate --charset gb2312 --source-font .tmp/monica-ui-font-sources/xiaolai_regular.ttf --target-font src/UI/Monica.UI.Console/wwwroot/fonts/Xiaolai-Regular.woff2

# NotoSerifSC-Variable.woff2
python skills/monica-ui-development/scripts/subset_ui_font.py --mode generate --charset gb2312 --source-font .tmp/monica-ui-font-sources/notoserifsc_variable.ttf --target-font src/UI/Monica.UI.Console/wwwroot/fonts/NotoSerifSC-Variable.woff2

# Verify a committed subset is current: repeat its source and target with --mode check
python skills/monica-ui-development/scripts/subset_ui_font.py --mode check --charset gb2312
```

Omit `--charset` when a subset should follow the gathered text only (localization resources plus `--extra-text` / `--extra-text-file`). After regenerating, update the font's `subset` and `audit` blocks in `font-provenance.json`. See [repository tooling](repository-tooling.md) for detached-skill flags.

## Local SVG Icons

`MoIcon` renders `MoIcons` catalog entries as inline SVG. Use [MoIcon authoring](moicon-authoring.md) for catalog updates and offline Lucide snapshot imports, and the [icon consumer contract](../../monica-ui-components/references/icons.md) for rendering, accessible labels and sizes. Bundle and license any additional font family locally.

## Offline Verification Checklist

- Confirm zero `https://` asset URLs in `wwwroot/**/*.css`, `*.razor`, `*.html`, and `*.js`, and zero runtime `.ttf`/`.otf`/`.woff` files under `*/wwwroot/fonts/`.
- Confirm the three CJK WOFF2 subsets pass `subset_ui_font.py --mode check --charset gb2312` with their recorded source and target, complete shared fonts preserve pinned `cmap`/metrics/axes, licenses live in `wwwroot/fonts/licenses/`, `font-provenance.json` is up to date, and no font file under `wwwroot/fonts/` is unreferenced.
- Verify in browser DevTools Network tab (cache disabled, offline or external requests blocked) that every CSS, JS, image, icon, and font loads locally with zero failed external requests and expected rendered glyphs.
