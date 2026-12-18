---
name: monica-application-ui
description: Design, implement or review business pages, forms, state and the presentation boundary of a Monica DDD application, including UI solution layout, project references, custom navigation, and local or remote application calls. Use for business application UI rather than framework diagnostic modules.
---

# Monica Application UI

Load `$monica-application` and the repository-designated application specification first. The same project specification owns backend and UI; do not create a competing UI architecture spec.

| Task | Read |
| --- | --- |
| Choose presentation projects, dependency direction, feature ownership, or deployment profile | [Presentation specification](references/presentation-specification.md) |
| Choose local invocation, remote publication, caller identity, or operation lifetime | [Application invocation](references/application-invocation.md) |
| Define a missing typed operation for a business page | `$monica-application-building-blocks` → `references/templates/application-contract.md` and `references/templates/operation.md` |
| Protect a Product page and its command | [Page and command example](references/feature-development.md#protect-a-product-page-and-command) and [host and handler permissions](../monica-infra-web/references/access-control.md#declare-and-enforce-a-permission) |
| Build a Product form, handle failures or submit a command | [Feature development](references/feature-development.md) |
| Copy a working page, draft guard and optional review drawer | [Ordering example](references/feature-development.md#copy-the-ordering-example) |
| Own the markup for a dialog or picker | [Headless interactions](../monica-ui-components/references/primitives.md) |
| Choose an optional viewer and check its package prerequisites | `$monica-ui-components` |
| Implement Blazor interactions, CSS isolation or browser storage | `$monica-ui-development` |
| Author resources or translated text | `$monica-ui-localization` |
| Prototype or audit interaction risks in the product layout | `$monica-ui-design` or `$monica-ui-audit` |
| Register foundation, routing, optional Shell, or application UI services | [UI hosting](../monica-infra-ui/references/application-hosting.md) |
| Verify behavior and invocation boundaries | `$monica-application-unit-testing` and browser smoke checks |

Ordinary business pages require no Monica module or forwarding Facade. Keep business rules and transactions in backend use cases. Select the server-side profile unless the project explicitly adopts a browser-compatible contract and transport boundary.
