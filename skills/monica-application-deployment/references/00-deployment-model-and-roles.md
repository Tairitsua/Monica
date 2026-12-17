# Place application roles

Select an AppId for each logical application. Each entry in `workloads` supplies its exact role identifiers and Kubernetes replica count. All replicas share that AppId and each process has its own instance identity. Preserve the site's deployment scope across releases. A separately built host is justified when native libraries, licensing or runtime requirements need a different artifact.

The chart emits a single complete `Deployment:Applications` object for every Pod and injects the current `Application__AppId` per Deployment. Every known role, including roles with Optional startup criticality, has exactly one owner in the scope. A pure caller can use `roles: []`. Validate each AppId by starting its actual artifact with the rendered topology in an isolated environment. This also verifies the assigned implementations are present. See the [shared placement contract](../../monica-infra-hosting/references/application-model.md).

## Compare combined and split placement

A release that adds or removes a known role also changes the placement contract. Update the site's role assignments for that release and qualify the candidate map. A routine image-only upgrade reuses the previous site's values.

The [combined example](../assets/helm-chart/examples/reference-combined.values.yaml) assigns both Ordering roles to one host. The [split example](../assets/helm-chart/examples/reference-split.values.yaml) starts the same image under two AppIds. The reporting host registers the scheduler, owns the backlog job and exposes the reporting HTTP receiver. The ordinary host still executes its included summary operation when the UI calls the generated API locally. An operation with a process-owned resource can declare `OperationPlacement.ActiveOwner` and use the project's configured remote invocation transport.

Verify the actual HTTP receiver and registered job on each process. The reference application's repository is an in-memory dictionary per process. A product relying on shared domain data supplies its shared store. Check the invocation and transaction contract when moving an operation that must execute remotely.

## Move an exclusive connection

For a handover from A to a new dedicated B, publish the complete map assigning the role to B with B at zero replicas. Roll A to the new placement and wait for every previous owner to release the external connection. Then raise B to its intended count and verify the external session. Both revisions have exactly one logical owner. Leave unrelated roles on A. Choose a project-specific handover when B already serves traffic or the resource requires fencing. A Deployment's Recreate strategy orders replacement within that Deployment.

For a shared external ingress, update the backend mapping for each affected operation and verify it through the published URL. Multiple roles can publish operations in the same domain.
