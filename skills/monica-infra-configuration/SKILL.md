---
name: monica-infra-configuration
description: Use when integrating Monica frozen Startup or Managed configuration, deployment inputs, file or EF Core stores, pure object validation, options diagnostics, reviewed mutations and rollback, or the configuration operator UI.
---

# Monica configuration

Choose `ConfigurationKind.Startup` for deployment inputs needed during host construction, and `ConfigurationKind.Managed` for store-backed runtime settings changed by operators.

| Task | Read |
| --- | --- |
| Read frozen Startup options before DI, configure deployment files, or compose a managed store and input plan | [Bootstrap and stores](references/bootstrap-and-stores.md) |
| Choose Startup or Managed ownership, declare validation rules, validate an instance, or interpret validation reports | [Options and validation](references/options-and-validation.md) |
| Inspect source precedence, preview and apply mutation groups, handle Manual writes, roll back, or configure distributed reload | [Runtime changes](references/runtime-changes.md) |
| Expose the Configuration operator UI, inspect sensitive configuration values, or interpret workspace diagnostics | [Configuration workbench](references/configuration-workbench.md) |

For module implementation, use `$monica-framework`, then `$monica-development`; for authoring configuration UI components, use `$monica-ui-development`.
