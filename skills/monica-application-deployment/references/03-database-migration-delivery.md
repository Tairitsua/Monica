# Deliver a database migration

The product owns its migration executable, CLI arguments, schema history and target selection. Use a runner image built alongside the candidate host. Initialize the schema before first install. Ordinary application replicas consume the prepared schema. See the [application migration contract](../../monica-application/references/05-database-migrations.md#deployment-runner-contract).

1. Run a read-only preflight against the intended database. Record the target identity, validated model, context histories and pending migration IDs. A query can exit successfully with a structured `pendingCount`; an explicit gate can exit nonzero when work remains. Missing databases, failed checks and connection errors have distinct failed outcomes.
2. When work is pending, confirm recovery and compatibility with every running version. Schedule incompatible changes during a maintenance window. Coordinate one writer per physical database across CI, operators and releases. Apply the reviewed plan using the runner's DDL identity.
3. Recheck all histories and require zero pending migrations. Retain per-context results before upgrading application workloads. After an interrupted run, inspect the committed histories before retrying.
4. Roll back application workloads only to an image compatible with the resulting schema. Helm manages release resources. Recovery of committed schema and data changes follows the database recovery plan.

## Optional upgrade hook

For compatible automated migrations the [hook Job](../assets/helm-chart/templates/job-migration.yaml) uses the pinned migration image and a pre-existing Secret in the release namespace. Set `migration.hook.enabled`, `migration.existingSecret` and the runner's explicit `migration.args`. The Secret supplies the exact environment keys understood by this executable. An application with a separate approved migration window leaves the hook disabled.

Helm runs a pre-upgrade Job before updating ordinary release resources. A failed Job fails the upgrade. Use explicit arguments that perform the intended apply or gate and return success only on the expected outcome. Verify logs, target identity and history with the product's real runner before adopting the hook. Archive results before a subsequent upgrade replaces the previous hook Job.
