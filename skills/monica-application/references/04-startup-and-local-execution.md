# Startup inputs and local execution

Use the production host and the [same placement model](03-unified-architecture.md#deployment-and-active-resources) for local development. Select a private environment file and an explicit AppId. **Manual mode still permits real writes.** Use isolated resources when the scenario must not affect a shared environment.

## Give each setting one authority

| Setting | Owner and lifecycle |
| --- | --- |
| Startup | Deployment supplies provider choices, credentials, endpoints and process identity. Composition validates and freezes them until restart. |
| Managed, the `[Configuration]` default | Runtime business settings use the effective store, reviewed changes and declared reload behavior. Even a setting requiring restart can be Managed. |

Place `Options{Purpose}` in the responsible project's root `Configurations/` folder. Keep persistence with the domain, integration with the role, shared technical policy in Infrastructure and whole-host selection in the host. Keep Protocol free of options and environment files.

Use the [configuration template](../../monica-application-building-blocks/references/templates/configuration.md) for declarations and persisted identity. Read Startup values through `GetStartupOptions<T>()` during composition. Validate prerequisites for each selected provider, including passive and manually callable operations. Omitted implementations need no unused credentials. See [options and validation](../../monica-infra-configuration/references/options-and-validation.md).

## Select the connected environment with files

Supply `Application:EnvironmentFiles` from the host configuration or launch profile. Keep private JSON under the host's `Environments/`, excluded from Git and ordinary build and publish output. Document deployment mounts independently. Selected files must exist and cannot include another list or Managed paths. Follow [host input precedence and reload](../../monica-infra-hosting/references/host-composition.md#select-startup-inputs).

The .NET environment controls Development features independently of the selected resources. A Development launch can connect to UAT. Debug and Release builds follow the same startup policy. Review [debug exposure](../../monica-infra-hosting/references/debug-mode.md) separately.

## One local host profile

For an artifact containing both Ordering roles, use a launch profile for the local AppId.

```json
{
  "profiles": {
    "Product.Host (UAT)": {
      "commandName": "Project",
      "environmentVariables": {
        "ASPNETCORE_ENVIRONMENT": "Development",
        "Application__EnvironmentFiles__0": "Environments/uat.local.json",
        "Application__AppId": "product-local",
        "Application__AutonomousWork": "false"
      }
    }
  }
}
```

The selected file supplies resources and a complete placement.

```json
{
  "Deployment": {
    "Scope": "product-uat",
    "Applications": {
      "product-local": {
        "AppName": "Product local development",
        "Roles": ["ordering", "ordering.reporting"]
      }
    }
  }
}
```

List every known role explicitly. A topology override replaces the whole map. Assign omitted implementations to remote owners. A file without the selected AppId fails composition. See [application model registration](../../monica-infra-hosting/references/application-model.md#compose-placement-and-registrations).

## Placement and automatic initiation are separate

`Application:AutonomousWork` defaults to true. A role placed elsewhere has Disabled autonomous resources. Eligible local resources are Manual when false and Automatic when true. Passive calls remain available subject to authority and health. HTTP receivers require active ownership. Register eligible Manual definitions using [native callbacks](03-unified-architecture.md#native-domain-and-role-registration).

Reserve `[ProcessLocal]` for finite seeder or hosted initialization of process memory. It can read inputs even on a passive replica. It cannot write shared state, publish, claim resources, advertise services, run a loop or start a held prerequisite.

## Use each capability's existing explicit operation

| Capability | Manual behavior |
| --- | --- |
| Jobs | Explicit runs use a fresh process-local memory store. See `$monica-infra-jobs` → `references/scheduler.md`. |
| Seeders | Explicitly run an eligible seeder and its unsatisfied eligible dependencies. See `$monica-infra-jobs` → `references/startup-seeding.md`. |
| Distributed subscriptions | Test delivery targets eligible local receivers without broker consumption. Handler writes remain real. See `$monica-infra-messaging` → `references/event-bus.md#manual-delivery-and-held-subscriptions`. |
| Hosted services | Exercise bounded operations directly. There is no generic run-once command. |
| DataChannel | Start a selected eligible setup. Startup-only HTTP mapping still requires startup. See `$monica-infra-messaging` → `references/data-channels.md`. |
| Outbox | Staging continues. Local scanning and delivery are held. Other workers can deliver committed rows. |
| Service discovery and telemetry | Registry reads, local diagnostics and explicit scraping remain available. Self-registration, heartbeat and Monica-configured OTLP export are held. |
| Managed configuration | Use [reviewed Manual changes](../../monica-infra-configuration/references/runtime-changes.md#definition-publication-and-manual-managed-values). Startup performs no publication or repair. |

Inspect held resources at startup or in the module workbench. Check actual readiness with the owning capability. A held prerequisite stays unavailable until satisfied. Only an automatic Required seeder gates startup until its first success. For held dependencies and manual retries, see `$monica-infra-jobs` → `references/startup-seeding.md`. Keep coordination identities aligned with the selected environment.
