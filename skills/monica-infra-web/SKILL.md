---
name: monica-infra-web
description: Compose Monica Minimal API application operations, ModelQuery, Swagger, authentication, authorization and CORS. Diagnose transport admission, binding, or API visibility.
---

# Monica Web integration

| Task | Read |
| --- | --- |
| Compose an HTTP host and choose the Web bundle or individual capabilities | [Web composition](references/web-composition.md) |
| Publish operation endpoints or diagnose route, binding, or role admission | [HTTP endpoints](references/endpoints-and-execution.md) |
| Inspect discovered units, naming diagnostics, or routing evidence | [Building Blocks catalog](references/building-block-catalog.md) |
| Publish resource reads and writes | [Resource operations](references/resource-operations.md) |
| Configure model fields, filter data, or project selected fields | [Model queries](references/model-query.md) |
| Map roles to named permission claims or evaluate live grants | [Application authorization](references/application-authorization.md) |
| Declare permissions, choose policies, protect resources or configure CORS | [Access control](references/access-control.md) |
| Encode stable grants in compact indexed claims | [Permission bits](references/permission-bit-authorization.md) |
| Issue and refresh JWTs or supply a background identity | [JWT authentication](references/jwt-authentication.md) |
| Configure Swagger documents or control the visibility of module routes | [API documentation and visibility](references/api-documentation-and-visibility.md) |

For typed behaviors and plan diagnostics, use [execution pipeline](../monica-infra-execution/references/execution-pipeline.md). For operation design, use `$monica-application-building-blocks`. For framework module implementation, use `$monica-framework`, then `$monica-development`.
