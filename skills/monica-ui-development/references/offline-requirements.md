# Offline/Intranet Requirements for Monica UI

## Overview

All UI modules and components in Monica must support offline/intranet environments. This document provides guidelines for ensuring UI components work without internet access.

## Core Requirements

### 1. No Online Font CDN

**Forbidden:**
- Never directly reference Google Fonts, Adobe Fonts, or any online font services
- Never use `@import url('https://fonts.googleapis.com/...')` in CSS
- Never use `<link href="https://fonts.gstatic.com/..." />` in HTML

**Required:**
- All runtime font files must be stored locally in the `wwwroot/fonts/` directory
- Runtime font files must use WOFF2 format to reduce package size
- Use local `@font-face` rules to reference fonts
- Do not keep TTF/OTF files in Monica UI packages; use them only as temporary conversion sources outside the committed UI package
- Store source TTF/OTF files in ignored tooling/cache paths such as `.tmp/monica-ui-font-sources/`, or pass them explicitly to conversion tools with `--source-font`

### 2. Local Font Storage

All runtime fonts must be stored as WOFF2 files in the project's `wwwroot/fonts/` directory:

```
Monica.UI/
└── wwwroot/
    └── fonts/
        ├── roboto/
        │   ├── roboto-regular.woff2
        │   ├── roboto-medium.woff2
        │   └── roboto-bold.woff2
        └── inter/
            ├── inter-regular.woff2
            └── inter-medium.woff2
```

### 3. No External CDN

All static resources must be local:
- CSS files
- JavaScript files
- Images
- Icons
- Any other assets

**Forbidden:**
```html
<!-- Never use external CDN -->
<link href="https://cdn.jsdelivr.net/..." rel="stylesheet" />
<script src="https://cdnjs.cloudflare.com/..."></script>
```

**Required:**
```html
<!-- Use local resources -->
<link href="_content/Monica.UI/css/theme.css" rel="stylesheet" />
<script src="_content/Monica.UI/js/app.js"></script>
```

### 4. Intranet Compatibility

Must consider environments without internet access:
- Corporate intranets
- Air-gapped networks
- Development environments without internet
- Production deployments in restricted networks

## Font Management

### Font Downloader Tool

This skill includes a font downloader script at `scripts/font_downloader.py`.

**Usage:**

```bash
# Download a single font from Google Fonts CSS URL
python font_downloader.py "https://fonts.googleapis.com/css2?family=Roboto:wght@400;500;700&display=swap"

# Download only the named unicode ranges when the CSS exposes subset labels
python font_downloader.py "https://fonts.googleapis.com/css2?family=Roboto:wght@400;500;700&display=swap" --subsets latin,latin-ext

# Download all project fonts (predefined in script)
python font_downloader.py --download-all

# Specify output directory
python font_downloader.py "CSS_URL" -o ./fonts

# Filter specific font weights
python font_downloader.py "CSS_URL" --weights 400,500,600

# Choose a different companion CSS manifest name
python font_downloader.py "CSS_URL" -o ./fonts --manifest theme-font-faces.css
```

**Requirements:** Python 3.6+, requests library (`pip install requests`)

Every successful run writes the WOFF2 files and a companion `font-faces.css` manifest in the output directory. The manifest points at the local files and preserves each face's `font-style`, `font-display`, `font-weight`, and `unicode-range` descriptors, so it can be loaded directly at runtime after copying the output as one unit. Use `--manifest` to choose a different manifest path relative to the output directory.

Google Fonts CSS commonly returns several `@font-face` rules for the same family and weight, one per unicode range. The downloader preserves each range with a collision-safe suffix and a matching rule in the generated manifest. Variable descriptors such as `font-weight: 100 700` remain ranges; `--weights 400` includes that face because the requested weight falls inside the range. Select every required subset deliberately, keep the manifest beside its shards (or update all relative URLs together), and inspect glyph coverage before committing. Never rename one downloaded shard as if it were the complete family.

### Shared font coverage and redistribution

For shared theme families, prefer a complete conversion from a pinned official source over a subset inferred from the current page or localization resources. A browser CSS response can contain many shards: keeping only its last URL can produce a valid WOFF2 file with almost no intended glyphs. Validate the decoded asset's cmap against the source, including all printable ASCII and the intended Latin/CJK coverage; a filename, file size or successful font load is insufficient. Preserve source glyph mappings, outlines, horizontal/vertical metrics and variation data, and declare the actual style and weight range. A static weight must not advertise a variable range.

`mo-fonts.css` shares complete variable assets for Playfair-derived editorial headings, Noto Serif SC, Nunito and Roboto. Noto Serif SC uses one full-source asset across aliases and weights rather than several complete copies or a page-text subset. This includes that pinned source's cmap, not every Unicode ideograph. Roboto retains its source width axis with normal CSS stretch at the default width of 100. Do not introduce loads for an unreferenced font merely because its source has been prepared. Existing specialized subsets such as Komi remain governed by their own regeneration contract below.

Keep the exact source license and copyright notice with the redistributed runtime asset. Record the official source URL, immutable upstream commit, source/output SHA-256, conversion tools and versions, glyph coverage, axes and any naming changes in `wwwroot/fonts/font-provenance.json`; store original licenses under `wwwroot/fonts/licenses/`. Source TTFs remain ignored tooling inputs. Where the license reserves a font name, conservatively rename derivative family, full, unique, PostScript, preferred/WWS family and variation-prefix identity records, including variable-instance PostScript names; preserve the original copyright/license records and the original license text. CSS aliases and filenames are independent of those internal names.

Verify the shipped asset against its pinned source after conversion or renaming. Offline glyph/metrics checks establish asset integrity; browser smoke checks must separately establish local requests, realized glyph ownership, wrapping and fallback behavior. For a complete CJK asset, measure cold and warm loading before making performance claims.

### Font Configuration

#### Step 1: Obtain fonts

Obtain a pinned official source with its original license for a complete shared family, or use the font downloader when the deliberately selected shards and their manifest meet the feature's maintained coverage contract.

#### Step 2: Copy or convert font files

Copy downloaded WOFF2 font files to the appropriate UI module's `wwwroot/fonts/` directory.

If a third-party source only provides TTF or OTF files, convert those source files to WOFF2 before adding them to Monica UI. Keep the original TTF/OTF files outside the committed runtime package unless they are needed by a non-web tool.

#### Step 3: Configure @font-face

When fonts came from `font_downloader.py`, copy the generated manifest with its WOFF2 files and import or bundle that manifest from the theme. It already contains the exact weight ranges and unicode coverage returned by the provider. If the files came from another source, add equivalent `@font-face` rules in theme CSS:

```css
@font-face {
    font-family: 'Roboto';
    font-style: normal;
    font-weight: 400;
    font-display: swap;
    src: url('../fonts/roboto/roboto-regular.woff2') format('woff2');
}

@font-face {
    font-family: 'Roboto';
    font-style: normal;
    font-weight: 500;
    font-display: swap;
    src: url('../fonts/roboto/roboto-medium.woff2') format('woff2');
}

@font-face {
    font-family: 'Roboto';
    font-style: normal;
    font-weight: 700;
    font-display: swap;
    src: url('../fonts/roboto/roboto-bold.woff2') format('woff2');
}
```

### Font File Formats

Use WOFF2 format for runtime web fonts. Do not add TTF, OTF, or WOFF fallback files to Monica UI packages unless a target browser constraint has been verified and documented:

```css
@font-face {
    font-family: 'Inter';
    src: url('../fonts/inter/inter-regular.woff2') format('woff2');
}
```

Full WOFF2 conversion preserves glyph coverage while reducing package size. Subset WOFF2 files may be used only when the required glyph coverage has been verified; otherwise CJK, emoji, or localized UI text can silently fall back to another font.

### Font Subsetting Workflow

Use `scripts/subset_ui_font.py` when a large source font should keep theme fidelity without inflating the NuGet package.

Source fonts are build inputs, not runtime assets:

```
.tmp/
└── monica-ui-font-sources/
    └── zcool_qingke_huangyou.ttf

Monica.UI/
└── wwwroot/
    └── fonts/
        └── Komi-ZCOOL-QingKe-HuangYou.woff2
```

Generate or refresh the committed WOFF2 subset:

```bash
python scripts/subset_ui_font.py --mode generate
```

Check that the committed subset is current after localization changes:

```bash
python scripts/subset_ui_font.py --mode check
```

The script defaults to `.tmp/monica-ui-font-sources/zcool_qingke_huangyou.ttf` and scans top-level `Monica*/Localization/**/*.json` resource files, excluding test projects. For non-default source storage, pass `--source-font <path>`. For text that is not in resource JSON yet, pass `--extra-text` or `--extra-text-file`.

## Local SVG icons

`MoIcons` and MudBlazor's built-in Material SVG constants render inline SVG fragments; they do not require an icon font. Prefer the shared `Monica.UI.Icons` catalog for Monica-owned icon choices. See [MoIcon authoring](moicon-authoring.md) for source imports, offline generation, and license packaging, and the [consumer contract](../../monica-ui-components/references/icons.md) for native rendering and Mud control slots.

Importing an updated Lucide snapshot is an explicit development operation. The checked-in catalog compiles locally; builds and application rendering must not fetch icons, scripts, fonts, or sprites from an external service. An application that deliberately uses another font-based icon family must bundle and license that font separately.

## Static Asset Checklist

Before deploying, verify:

- [ ] All runtime fonts are stored as WOFF2 in `wwwroot/fonts/`
- [ ] No TTF/OTF runtime font files are committed to Monica UI packages
- [ ] Source TTF/OTF fonts stay in ignored local tooling/cache paths such as `.tmp/monica-ui-font-sources/`, or are supplied with `--source-font`
- [ ] WOFF2 subsets are regenerated and checked after localization resource changes
- [ ] Shared font assets preserve the intended pinned source cmap, metrics and variable axes
- [ ] Shipped source licenses and copyright notices are unchanged; derivative identity records respect reserved names
- [ ] Font provenance records immutable sources, tools, hashes, coverage and naming changes
- [ ] All CSS files are local (no external `@import`)
- [ ] All JavaScript files are local
- [ ] All images are local
- [ ] Icons use compiled local SVG fragments; any separately selected icon fonts are local
- [ ] No external CDN references in HTML/Razor
- [ ] No external CDN references in CSS
- [ ] No external CDN references in JavaScript

## Testing Offline Compatibility

### Method 1: Network Disconnection

1. Disconnect from the internet
2. Run the application
3. Verify all UI renders correctly
4. Check browser console for failed resource loads

### Method 2: Browser DevTools

1. Open browser DevTools
2. Go to Network tab
3. Check "Disable cache"
4. Select "Offline" throttling
5. Reload the page
6. Verify no external requests fail

### Method 3: Hosts File Block

Add entries to hosts file to block common CDNs:

```
# Block CDNs for testing
127.0.0.1 fonts.googleapis.com
127.0.0.1 fonts.gstatic.com
127.0.0.1 cdn.jsdelivr.net
127.0.0.1 cdnjs.cloudflare.com
```

## Common Issues and Solutions

### Issue: Missing Font

**Symptom:** Text appears in fallback font (e.g., Times New Roman)

**Solution:**
1. Check if font file exists in `wwwroot/fonts/`
2. Verify `@font-face` rule in CSS
3. Check path in `src: url(...)` is correct
4. Ensure font file is copied during build

### Issue: Missing Icons

**Symptom:** An SVG icon is absent or invisible

**Solution:**
1. Confirm that the supplied fragment is nonblank and has no outer `<svg>` wrapper
2. Inspect the rendered SVG's view box, dimensions, inherited color, and group paint
3. Check that parent isolated CSS reaches the actual icon root and does not hide it
4. If this is an explicitly selected font-based icon family, separately inspect its local font file and `@font-face` rule

### Issue: Broken Images

**Symptom:** Images show broken image icon

**Solution:**
1. Verify image file exists in `wwwroot/`
2. Check image path in HTML/CSS
3. Ensure image is included in project

### Issue: JavaScript Error

**Symptom:** Console shows failed script load

**Solution:**
1. Verify script file exists locally
2. Check script path in HTML
3. Remove any external script references

## Build Verification

Add a build step to verify no external references:

```bash
# Search for external URLs in CSS files
grep -r "https://" --include="*.css" wwwroot/

# Search for external URLs in Razor files
grep -r "https://" --include="*.razor" .

# Search for external URLs in HTML files
grep -r "https://" --include="*.html" .

# Check for oversized runtime font formats
find . -path "*/wwwroot/fonts/*" \( -name "*.ttf" -o -name "*.otf" -o -name "*.woff" \) -print
```

Any results should be reviewed and potentially replaced with local resources.

## Module-Specific Notes

### Monica.UI

Main UI module containing core themes, styles, base fonts, and the compiled MoIcons SVG catalog. Original icon sources stay outside `wwwroot`.

### Monica.Framework.UI

Framework-level UI components. Should reference fonts from Monica.UI or include its own copies.

### Monica.JobScheduler.UI

Job scheduler UI module. Should ensure all charting/visualization libraries are local.

### Monica.Configuration.UI

Configuration dashboard. Should ensure all form and data display components work offline.

## Font Fallback Strategy

Define appropriate fallback fonts:

```css
body {
    font-family: 'Roboto', 'Segoe UI', 'Helvetica Neue', Arial, sans-serif;
}

.code {
    font-family: 'JetBrains Mono', 'Cascadia Code', 'Consolas', monospace;
}
```

This ensures readable text even if primary font fails to load.

## Summary

1. **Never use external CDNs** - All resources must be local
2. **Download and bundle fonts** - Use WOFF2 files; convert TTF/OTF sources before committing
3. **Test offline** - Verify UI works without internet
4. **Check build output** - No external URL references
5. **Use fallback fonts** - Ensure readable text in all cases
