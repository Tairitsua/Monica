---
name: monica-application-building-blocks
description: Choose and implement Monica application building blocks for commands, queries, domain state, persistence, events, jobs, configuration and continuous consumers. Use for composition, naming, placement and metadata reviews, not infrastructure setup.
---

# Monica application building blocks

## Start here

Read `$monica-application` L1 and the repository's `<project>-application-spec` first, even on direct invocation. Use this skill to choose the smallest set of building blocks, their code shape, names and placement. Open the matching template directly if you know the task. Its infrastructure links lead to the owners of registration and runtime behavior.

For a new feature, start with the object that can reject an invalid change. For a review, trace one caller to that object and identify which effects must still happen if the process stops.

## Choose a building block

| Business task | Primary building block | Template |
| --- | --- | --- |
| Publish shared methods | `ApplicationContract` | [Application contract](references/templates/application-contract.md) |
| Implement a command, query, or HTTP resource | `CommandHandler`, `QueryHandler`, `ResourceService` | [Command](references/templates/operation.md#approve-an-order), [query](references/templates/operation.md#read-an-order-summary) or [HTTP-only action](references/templates/operation.md#http-only-actions) |
| Protect an aggregate transition or persisted state | `Entity` | [Entity](references/templates/entity.md) |
| Coordinate a rule spanning domain objects | `DomainService` | [Domain service](references/templates/domain-service.md) |
| Load a tracked aggregate or project a read | `Repository` | [Repository and context](references/templates/repository.md) |
| Describe a fact for EventBus consumers | `DomainEvent` | [Event contract](references/templates/domain-event.md) |
| React to local, distributed or batched deliveries | `LocalEventHandler` or `DistributedEventHandler` | [Event handler](references/templates/event-handler.md) |
| Schedule recurring work or trigger a separate run | `IJob` or `IJob<TArgs>` | [Job](references/templates/job.md) |
| Define a Startup or Managed setting | `Configuration` | [Options](references/templates/configuration.md) |
| Declare named endpoint and middleware pipelines | `DataChannelSetup` | [Data channel setup](references/templates/data-channel-setup.md) |
| Own a connection or continuous consumer | `HostedService` | [Hosted service](references/templates/hosted-service.md) |

For [resource operations](references/model/adapters-and-support-types.md#resource-operations), [startup seeders](references/model/adapters-and-support-types.md#startup-seeder) or [Facades, mappers and helpers](references/model/adapters-and-support-types.md#facade-and-other-support-types), go straight to the relevant boundary.

## Choose execution semantics

- For a reusable operation, select a [typed contract](references/templates/application-contract.md) and its role-owned [implementation](references/templates/operation.md). Keep private steps on their existing owner.
- For writes that must succeed together, start with [local composition](references/scenarios/composition-by-semantics.md#what-must-commit-together) through the generated client. Check the enclosing transaction before adding a second commit.
- For an event, distinguish an in-transaction reaction from [ordinary publication and durable delivery](references/scenarios/composition-by-semantics.md#what-must-survive-failure).
- For slow work, choose [execution and retries](references/scenarios/composition-by-semantics.md#who-owns-execution). For progress and cancellation use `$monica-infra-coordination` → `references/task-progress.md`.

## Resolve model and placement questions

- [Discovered kinds](references/model/building-blocks.md): distinguish classification from metadata coverage.
- [Naming and placement](references/model/naming-and-placement.md): choose files, large-role topics or product specializations.
- [Metadata and requirements](references/model/metadata-and-requirements.md): resolve template placeholders and record coverage gaps without inventing evidence.
- [Adapters and support types](references/model/adapters-and-support-types.md): decide whether a separate type has a real responsibility.

## Follow connected scenarios

- [Compose by semantics](references/scenarios/composition-by-semantics.md) as an order workflow gains new requirements.
- [Trace a local HTTP use case](references/scenarios/connected-use-case.md) from operation method to tracked mutation and materialized read.
- [Protect concurrent aggregate writes](references/scenarios/aggregate-concurrency.md) across all entry points and replicas.
