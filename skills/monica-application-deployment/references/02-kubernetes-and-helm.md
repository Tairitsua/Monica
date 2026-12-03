# Deploy to Kubernetes

Copy the directory containing the [chart](../assets/helm-chart/Chart.yaml) into your product and prepare a [versioned package](01-containers-and-artifacts.md). Start a site values file from the [site example](../assets/helm-chart/examples/site.values.example.yaml). Keep infrastructure under its existing owner across an application upgrade. Independent frontends and stateful dependencies can have separate releases when their lifecycle warrants it.

## Site inputs

| Input | Effect |
| --- | --- |
| `deployment.scope` | Stable scope shared by the site's logical applications. |
| `workloads.<AppId>` | Complete placement. Each entry declares `roles`. Replicas default to one and zero is valid. Optional `name` supplies the Kubernetes name suffix for a long or non-DNS AppId. The resulting release-prefixed Service name must be unique and fit 63 characters. |
| `startup` | Non-sensitive host configuration sections. The chart generates the topology and selects host identity. Managed settings remain in the configured Managed store. |
| `existingSecret` | Existing Secret containing .NET environment variable names for credential-bearing Startup options, such as `DatabaseOptions__ConnectionString`. Create it in the target namespace before installation. |
| `global.imageRegistry`, `imagePullSecrets` | Optional destination registry and namespace-local registry authentication references. |
| `probes.enabled` | Defaults to true for hosts mapping Monica HealthCheck. Startup and liveness call `/alive`; readiness calls `/health`. Adapt probes if the product owns different routes. |

A single ConfigMap mounts `monica-environment.json` and a checksum on the Pod template triggers replacement on configuration changes. Startup inputs freeze per process. Restart affected workloads when an external Secret used through environment variables changes. See [Startup and Managed ownership](../../monica-application/references/04-startup-and-local-execution.md) and [role health](../../monica-infra-observability/references/health-checks.md).

Add `Services` under `startup` when the product binds endpoint discovery. Configure logical invocation targets in the host as required. Ordinary Kubernetes Service DNS works for direct HTTP addressing. Select ingress affinity when an interactive client needs the same backend and the ingress supports that affinity. Configure per-workload disruption budgets and shutdown grace periods according to the product's availability and draining behavior.

## Install and verify

```sh
helm template "$release" "$package" -n "$namespace" -f site.values.yaml
helm install "$release" "$package" --kube-context "$context" -n "$namespace" \
  -f site.values.yaml --wait --timeout 5m
```

Prepare the namespace, referenced Secrets and required external stores before installation. Check the deployed replicas, health endpoints and a business operation through the Service. For a placement change exercise the [role handover](00-deployment-model-and-roles.md).
