---
name: monica-infra-jobs
description: Use when adding Monica JobScheduler recurring or triggered jobs, choosing its store and scope, operating or diagnosing scheduled executions, or configuring startup seeders and their readiness behavior.
---

# Monica jobs and seeders

Choose JobScheduler for recurring or on-demand work with managed execution history; choose Seeder for finite startup work with dependency ordering and readiness requirements.

| Task | Read |
| --- | --- |
| Register recurring or typed triggered jobs, choose store and scope, or tune lease and worker options | [Scheduler](references/scheduler.md) |
| Enqueue, trigger, or cancel work, inspect history or analytics, update policies, or retire definitions via API | [Scheduler operations](references/scheduler-operations.md) |
| Expose the JobScheduler operator UI or interpret runtime, overview, and analytics panels | [Scheduler workbench](references/scheduler-workbench.md) |
| Declare startup seeders, order dependencies, run explicit batches, or diagnose readiness | [Startup seeding](references/startup-seeding.md) |

For application job placement, use `$monica-application-building-block-development`. For framework module or worker implementation, use `$monica-framework`, then `$monica-development`.
