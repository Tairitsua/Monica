---
name: monica-ui-design
description: Design or prototype a Monica page, page family or interaction before or alongside Blazor implementation. Use for task analysis, visual direction, browser prototypes and implementation handoff.
---

# Monica UI design

Identify the user, the decision and the owning document. Inspect the current route and the data and actions it can actually supply.

- **Product** follows the application's layout, accessibility and visual conventions. A form may need only fields, validation and a clear next action.
- **Console** follows the workbench's evidence and navigation contracts, with or without a shell. Choose visual emphasis proportional to the task. An investigation may need a timeline while a permission denial needs an explanation and a safe way out.

| Task | Read |
| --- | --- |
| Choose content, evidence, scope and actions | [Design method](references/design-method.md) |
| Build a browser prototype or extend a page family | [Prototype practice](references/aesthetics-guidelines.md) |
| Model an inspector or modal drawer | [Inspectors and drawers](references/aesthetics-guidelines.md#inspectors-and-drawers) |
| Validate the prototype and prepare implementation | [Verification and handoff](references/aesthetics-guidelines.md#verification) |
| Compose a Console workbench | `$monica-ui-development` → `references/monica-workbench-design-language.md` |
| Map Console data to roles, surfaces and type | `$monica-ui-development` → `references/monica-visual-language.md` |
| Model localized timestamps | `$monica-ui-components` → `references/time-display.md#prototype-time-display` |

Deliver the requested sketch, specification or working prototype. When implementation is requested, continue in the same task with `$monica-application-ui` for business pages or `$monica-ui-development` for framework workbenches. Resolve consequential product decisions with the owner.
