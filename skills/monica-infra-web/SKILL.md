---
name: monica-infra-web
description: Compose Monica Web API, typed CRUD, ModelQuery, Swagger, authentication, authorization and CORS. Use to diagnose endpoint admission or inspect the Building Blocks catalog.
---

# Monica Web integration

| Task | Read |
| --- | --- |
| Compose an HTTP host and choose the Web bundle or individual capabilities | [Web composition](references/web-composition.md) |
| Publish request endpoints or diagnose a missing route or role rejection | [HTTP endpoints](references/endpoints-and-execution.md) |
| Inspect discovered units, naming diagnostics or routing evidence | [Building Blocks catalog](references/building-block-catalog.md) |
| Publish typed CRUD reads and declare resource write actions | [Typed CRUD services](references/typed-crud.md) |
| Configure model fields, resolve query names, filter data, or project selected fields | [Model queries](references/model-query.md) |
| Declare permissions, configure host rules, enforce resource checks, or add JWT authentication and CORS | [Access control](references/access-control.md) |
| Configure Swagger documents or control the visibility of module routes | [API documentation and visibility](references/api-documentation-and-visibility.md) |

For typed behaviors and plan diagnostics, use `$monica-infra-execution` → `references/execution-pipeline.md`. For application request and handler design, use `$monica-application-building-blocks`. For module implementation, use `$monica-framework`, then `$monica-development`.
