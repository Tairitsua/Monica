---
name: monica-infra-execution
description: Call published Monica operations, configure application invocation, caller context and authority routing, register execution behaviors, consume Result envelopes, or diagnose local and remote exceptions.
---

# Monica application execution

| Task | Read |
| --- | --- |
| Choose `[ApplicationOperation]` or `[HttpEndpoint]`, generate domain APIs, select delivery or transaction participation | [Invocation](references/invocation.md) |
| Capture the caller, scope a single authority decision or authenticate internal transport | [Caller context and authority](references/caller-context-and-authority.md) |
| Register behaviors, diagnose a missing plan or inspect the pipeline workbench | [Execution pipeline](references/execution-pipeline.md) |
| Construct, inspect or forward an outcome, including nullable data and pages | [Result envelopes](references/results.md) |
| Interpret local and remote failures or control response diagnostics | [Exception diagnostics](references/exception-diagnostics.md) |

For HTTP authentication, permissions and CORS use `$monica-infra-web` → `references/access-control.md`. For application code placement use `$monica-application-building-block-development`.
