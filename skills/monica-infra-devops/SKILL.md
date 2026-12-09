---
name: monica-infra-devops
description: Register and operate Monica independent DevOps workbenches and host utilities, including Git working copies, FileOps, Terminal, Kubernetes, connectivity and text utilities, system information, and controlled OpenAPI workbench.
---

# Monica DevOps and host utilities

Register only the independent operational workbenches required by this host; all Blazor pages follow the shell access policy configured through `$monica-infra-ui` (`references/shell-and-access.md`).

## DevOps workbenches

| Task | Read |
| --- | --- |
| Manage disposable Git working copies, inbound webhooks, sync history, and credentials | [Git workspace](references/git-workspace.md) |
| Browse and manage scoped host files | [FileOps workspace](references/fileops-workspace.md) |
| Execute host commands or inspect terminal sessions and cancellation | [Terminal workspace](references/terminal-workspace.md) |
| Inspect Kubernetes resources, operate Services, or publish NodePorts | [K8S operations](references/k8s-workspace.md) |

## Host utilities and API explorer

| Task | Read |
| --- | --- |
| Run host connectivity probes (ICMP/TCP/HTTP) or JSON/text transforms | [Utilities](references/utilities.md) |
| Inspect host identity, uptime, startup timing, or opt-in self-restart | [System information](references/system-information.md) |
| Browse OpenAPI contracts, configure workbench access or add toolbar links | [Swagger workbench](references/swagger-ui.md) |

For UI shell hosting and authorization policies, use `$monica-infra-ui`. For shared Blazor UI components, use `$monica-ui-components`.
