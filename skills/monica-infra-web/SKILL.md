---
name: monica-infra-web
description: Compose Monica Web API, typed CRUD, ModelQuery, Swagger, authentication, authorization and CORS. Use to diagnose endpoint admission, inspect the Building Blocks catalog or register and troubleshoot execution behaviors.
---

# Monica Web integration

| Task | Read |
| --- | --- |
| Compose an HTTP host and choose the Web bundle or individual capabilities | [Web composition](references/web-composition.md) |
| Publish request endpoints or diagnose a missing route or role rejection | [HTTP endpoints](references/endpoints-and-execution.md) |
| Register an execution behavior or diagnose a missing plan | [Execution pipeline](references/execution-pipeline.md) |
| Inspect discovered units, naming diagnostics or routing evidence | [Building Blocks catalog](references/building-block-catalog.md) |
| Publish typed CRUD reads and declare resource write actions | [Typed CRUD services](references/typed-crud.md) |
| Configure model fields, resolve query names, filter data, or project selected fields | [Model queries](references/model-query.md) |
| Configure JWT authentication, permission checks, or CORS | [Access control](references/access-control.md) |
| Configure Swagger documents or control the visibility of module routes | [API documentation and visibility](references/api-documentation-and-visibility.md) |

For application request and handler design, use Building Block development in `$monica-application-building-block-development`. For module implementation, use `$monica-framework`, then `$monica-development`.

If a named skill is unavailable, use `$monica-guide` to resolve the verified Monica checkout (`source resolve --repository monica --json`) and read its canonical `skills/<name>/SKILL.md` and specified reference.
