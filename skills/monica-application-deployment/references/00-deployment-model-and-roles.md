# Place application roles

Select an AppId for each logical application. Each entry in `workloads` supplies its exact role identifiers and Kubernetes replica count. All replicas share that AppId and each process has its own instance identity. Preserve the site's deployment scope across releases. A separately built host is justified when native libraries, licensing or runtime requirements need a different artifact.

The chart emits a single complete `Deployment:Applications` object for every Pod and injects the current `Application__AppId` per Deployment. Every known role, including roles with Optional startup criticality, has exactly one owner in the scope. A pure caller can use `roles: []`. Validate each AppId by starting its actual artifact with the rendered topology in an isolated environment. This also verifies the assigned implementations are present. See the [shared placement contract](../../monica-infra-hosting/references/application-model.md).

## Compare combined and split placement

A release that adds or removes a known role also changes the placement contract. Update the site's role assignments for that release and qualify the candidate map. A routine image-only upgrade reuses the previous site's values.

**Moving a role can leave a typed call local.** The [combined example](../assets/helm-chart/examples/reference-combined.values.yaml) assigns both Ordering roles to one host. The [split example](../assets/helm-chart/examples/reference-split.values.yaml) starts the same image under two AppIds. Reporting owns its job and HTTP receivers. Ordering still executes its packaged summary operation locally under the default `LocalWhenAvailable` placement.

For a process-owned resource, follow [invocation placement and the two-process example](../../monica-infra-execution/references/invocation.md#application-hosts-placement-and-authority). Verify the actual receiver and registered job on each process. Each reference process has its own dictionary. Supply shared storage for data that must agree across processes.

## Move an exclusive connection

For a handover from A to a new dedicated B, publish the complete map assigning the role to B with B at zero replicas. Roll A to the new placement and wait for every previous owner to release the external connection. Then raise B to its intended count and verify the external session. Both revisions have exactly one logical owner. Leave unrelated roles on A. Choose a project-specific handover when B already serves traffic or the resource requires fencing. A Deployment's Recreate strategy orders replacement within that Deployment.

For a shared external ingress, update the backend mapping for each affected operation and verify it through the published URL. Multiple roles can publish operations in the same domain.
