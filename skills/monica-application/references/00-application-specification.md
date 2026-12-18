# Shared application specification

Read [Application](../SKILL.md), the repository-designated `<project>-application-spec` and the template for the work. Apply the same rules during design, implementation and review.

## Rule strength

| Kind | How to use it |
| --- | --- |
| **Mandatory** | Follow a stated requirement, prohibition or required convention within the adopted profile. A deviation requires an explicit human decision on its scope. |
| **Allowed** | Select and combine documented options within their prerequisites. The feature authorization covers ordinary composition. |
| **Example** | Names, code, placeholders and trees illustrate decisions. Create only the types and projects needed for the feature. |

Defaults guide selection. A project may adopt a specific choice as a local convention. Compilation and discovery establish technical eligibility only.

## Shared and project ownership

Shared skills own architecture, development conventions and runtime contracts. The [project specification](02-project-specification-skill.md) records only adopted choices and exceptions affecting future work. A product specialization preserves its native building block kind and execution semantics.

Use current source and executable tests to establish actual behavior. If it conflicts with an approved rule, correct the implementation or follow [specification evolution](01-specification-evolution.md). A missing example alone leaves existing choices available.
