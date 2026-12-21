---
name: monica-infra-messaging
description: Use when integrating Monica EventBus, Kafka, DataChannel pipelines, or SignalR hubs and diagnosing their transport, delivery, and provider configuration.
---

# Monica messaging

Choose the communication boundary before the transport; database-coupled delivery also needs the persistence skill's [transactional events](../monica-infra-persistence/references/transactional-events.md).

| Task | Read |
| --- | --- |
| Notify typed handlers, batch transport publication or consumption, bound processing retries, or configure dead-letter handling | [EventBus](references/event-bus.md) |
| Inspect EventBus subscriptions, transport status, providers, or diagnostic listeners | [EventBus diagnostics](references/event-bus-diagnostics.md) |
| Configure the Kafka console or inspect broker clusters, topics, consumer groups, and offset samples | [Kafka console](references/kafka-console.md) |
| Send through or inspect a named bidirectional pipeline owned by one host | [DataChannel](references/data-channels.md) |
| Settle a durable write after interruption or decide whether replay is safe | [DataChannel write recovery](references/data-channel-recovery.md) |
| Invoke typed methods on connected Web clients or inspect a browser debug session | [SignalR](references/signalr.md) |

For application calls and generated API clients, use `$monica-infra-execution` → `references/invocation.md`. For application contract placement, use `$monica-application-building-blocks`. For framework transport or module implementation, use `$monica-framework`, then `$monica-development`.
