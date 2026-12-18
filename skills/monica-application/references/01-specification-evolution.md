# Evolve an application specification

Identify the business requirement and try existing building blocks and infrastructure first. Decide whether the change affects a shared rule, a local convention or only the feature.

| Change | Action |
| --- | --- |
| A moved type or obsolete fact in an existing rule | Correct the reference from source or tests. Preserve the intended rule. |
| A handler, job, state transition, supported transaction mode or new combination of capabilities | Implement and test within the feature's authorization. No specification change is needed for ordinary composition. |
| An observable business promise changes, such as acknowledging acceptance before processing | Resolve the product decision and update its requirements and acceptance criteria. |
| A new architectural responsibility, dependency direction, reusable product base family, execution model or mandatory rule exception | Identify the contract gap and obtain a human decision before adopting the change. |
| Existing code violates the approved specification | Apply the approved rule to new work and track remediation with its owner. |

Using an adopted base class or moving slow I/O outside a transaction is ordinary composition when guarantees are preserved. Changing how dispatch, scope, commit, rollback or recovery work is an execution contract decision.

For an actual gap, show the exact rule, why existing composition is insufficient, the smallest proposed change and affected consumers. Include lifecycle and verification where material. Continue independent work that fits the approved contract.

Record an approved difference with its scope, rationale, conditions and evidence at the [project owner](02-project-specification-skill.md). Use an existing governed Workflow Change when one applies. Otherwise existing history or a decision record suffices. Reuse valid approvals within scope. General Monica guidance belongs in its owning skill. Replace superseded guidance and update affected routes, examples and checks together.
