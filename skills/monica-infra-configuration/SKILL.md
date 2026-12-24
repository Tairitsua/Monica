---
name: monica-infra-configuration
description: Use when integrating Monica frozen Startup or Managed configuration, file or database stores, deployment inputs, instance validation, typed IOptionsEditor edits, runtime mutation and rollback, or the Configuration workbench.
---

# Monica configuration

Choose `ConfigurationKind.Startup` for deployment inputs required during host construction. Choose `ConfigurationKind.Managed` for operator-editable options with a registered Store.

| Task | Read |
| --- | --- |
| Bind frozen Startup options before DI, configure deployment files, select a store or supply read-only seeds | [Bootstrap and stores](references/bootstrap-and-stores.md) |
| Declare options and rules, validate an instance, or choose startup and runtime validation behavior | [Options and validation](references/options-and-validation.md) |
| Read or edit one Managed definition from a dedicated screen, service or module without depending on the workbench | [Typed options editing](references/typed-editing.md) |
| Inspect sources and documents, apply changes, interpret commit outcomes, undo audited changes, capture or restore snapshots, or configure distributed reload | [Runtime changes](references/runtime-changes.md) |
| Register the Configuration workbench, edit and review configuration, or inspect diagnostics | [Configuration workbench](references/configuration-workbench.md) |

For framework implementation use `$monica-framework` and the routed companion skill. For workbench component development use `$monica-ui-development`.
