---
name: monica-ui-localization
description: Localize Monica Blazor pages, controls and navigation. Use for IStringLocalizer, resource registration, paired zh-CN and en-US JSON files, missing translations and validator failures.
---

# Monica UI localization

Localize every user-facing string, including validation messages, pager labels, dialog actions, notifications and accessible names. Keep both languages in the owning project's `Localization/` directory.

| Task | Read |
| --- | --- |
| Create a resource and register it for Product or Console | [Resource setup](references/localization-guide.md#register-a-resource) |
| Replace hardcoded text, format values or pass a localizer to a helper | [Component text](references/localization-guide.md#localize-component-text) |
| Set a Console page title, category or navigation override | [Navigation labels](references/localization-guide.md#localize-console-navigation) |
| Fix raw keys, resource mismatches or validation errors | [Diagnosis](references/localization-guide.md#diagnose-translation-failures) |
| Choose host cultures and expose the language switcher | `$monica-infra-ui` → `references/theme-and-localization.md#localization-setup` |

## Validate changes

Finish every localization change by running the strict validator from the Monica repository root.

```bash
python skills/monica-ui-localization/scripts/validate_localization.py --strict
```

For another checkout, invoke the installed skill's `scripts/validate_localization.py` by its resolved path with `--root <project-root> --strict`. Add `--summary` for a short report or `--json` for automation. Require a zero exit code. Check the changed interaction in both languages, including text supplied by child controls.
