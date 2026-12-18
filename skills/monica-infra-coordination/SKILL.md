---
name: monica-infra-coordination
description: Coordinate Monica instances using distributed locks, renewable leases, shared state stores, task progress, service registration and endpoint discovery. Use for provider selection, lease ownership, discovery failures and operator workbenches.
---

# Monica coordination and shared state

| Task | Read |
| --- | --- |
| Select a lock provider, configure shared lock keys, or check lease constraints | [Lockers](references/lockers.md) |
| Select keyed SQL/Redis lease authorities, coordinate repeat-safe maintenance, or validate a protected transaction | [Coordinator leases](references/leases.md) |
| Inspect lease holders, configure cached inventory queries, or expose operator revocation | [Lease workbench](references/lease-workbench.md) |
| Configure registry/worker roles, leader leases, or outbound endpoint discovery | [Service discovery](references/service-discovery.md) |
| Expose the Service Discovery UI or interpret registry, topology, and endpoint evidence | [Service discovery workbench](references/service-discovery-workbench.md) |
| Store key-value state or choose a provider | [State stores](references/state-stores.md) |
| Report task progress, observe snapshots, or coordinate multi-service progress and cancellation | [Task progress](references/task-progress.md) |

For role placement use `$monica-infra-hosting` → `references/application-model.md`. For business data and commit boundaries use `$monica-infra-persistence` → `references/transactions.md`.
