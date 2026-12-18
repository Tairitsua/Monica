# Project Application Specification

A repository-owned `<project>-application-spec` tells a developer who knows Monica what to do differently in this project. Use the [entrypoint template](../assets/project-application-spec/SKILL.md.template) in the repository's declared skill source and route to it from `AGENTS.md` or equivalent. The entrypoint loads `$monica-application`. A project following shared defaults needs only that entrypoint.

Record choices that affect future code or review. Examples include a product base type, a local naming rule or a scoped exception. For a stable deployment baseline, identify co-located roles, shared connections and remote-only calls. Link to [transaction participation](../../monica-infra-persistence/references/transactions.md#shared-and-independent-api-calls) and a representative integration test. Keep mutable deployment maps in host configuration. Record the rationale and approval scope for exceptions through [specification evolution](01-specification-evolution.md).

Keep short rules in the entrypoint. Split a reference only when a developer can load it independently for a specific task. Read ordinary business behavior from its existing requirements and tests, topology from source and configuration, and operational procedures from their owner. Leave implementation details in code. Removing material from a skill does not require copying it into another document.

Update the spec when an adopted difference changes. Replace superseded rules in place and remove duplicates and obsolete entries. An ordinary feature, a new combination of Building Blocks or a migration task can ship without a spec edit.

For example, an application can use the shared Handler, DomainService and event contracts to implement a new business operation without adding a rule. If the project adopts a history-aware CRUD base for a defined set of adapters, record that choice once for future adapters. Changes to an individual adapter's filtering or business limits stay with that feature.
