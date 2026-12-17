# Native theme and font tooling

## Palette checks

In a Monica checkout, run these repository commands.

```text
python scripts/validate_ui_theme_tokens.py
python -m unittest discover -s scripts/tests -p test_ui_theme_tokens.py
python skills/monica-ui-localization/scripts/validate_localization.py --strict
```

The validator reads the built-in theme identities and the native palette directly. It checks each light and dark mode for missing roles, unresolved or cyclic aliases, and invalid RGB channels. Component scans also flag unapproved color names and private theme namespaces. The checks do not replace [browser verification](theme-authoring-pitfalls.md).

## Inspect the resolved dependency source

Resolve any external renderer version from the consuming project's package metadata. Use `inspect-dependency-source` when available for exact dependency behavior. Keep dependency sources read-only.

## Default paths belong to the containing Monica checkout

Repository discovery searches upward from the script for the nearest `Monica.slnx`
file. Canonical `skills/`, `.agents/skills/`, and `.claude/skills/` scripts therefore
share the same repository defaults. The caller's working directory does not choose
a repository default. Detached or globally installed skills have no implicit
repository cache, font target, or resource discovery root; importing the scripts
and requesting help still work.

## Font subset defaults and explicit paths

Within a Monica checkout, `subset_ui_font.py` defaults to:

- Input: `.tmp/monica-ui-font-sources/zcool_qingke_huangyou.ttf`.
- Output: `src/UI/Monica.UI.Console/wwwroot/fonts/Komi-ZCOOL-QingKe-HuangYou.woff2`.
- Text: `src/*/Monica*/Localization/**/*.json`, excluding `Monica.Testing` and `Monica.Testing.UI`.
- Charset: `localization` unless `--charset gb2312` is passed; Monica's CJK assets use `gb2312`.

Explicit `--localization-dir` values replace repository resource discovery and can
be repeated. Extra text remains additive, and `--charset gb2312` adds every GB2312
character plus the common punctuation and symbol ranges to the gathered text.
Run these commands from the detached `monica-ui-development` skill directory.
Supply explicit source and target paths plus localization directories or a text input.

```text
python scripts/subset_ui_font.py --source-font <source.ttf> --target-font <target.woff2> --localization-dir <resources>
python scripts/subset_ui_font.py --mode check --source-font <source.ttf> --target-font <target.woff2> --extra-text-file <required-text.txt>
```

Omitted implicit defaults produce actionable flag diagnostics only when executing
the command. Explicit targets outside a Monica checkout remain valid and are
reported by their absolute paths. See [offline asset requirements](offline-requirements.md#font-subsetting-workflow)
for glyph coverage and packaging constraints; keep source TTF/OTF files outside UI
runtime packages.
