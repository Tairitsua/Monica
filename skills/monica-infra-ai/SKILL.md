---
name: monica-infra-ai
description: Publish public application operations, framework facades and Skill tools through MCP or chat. Embed the page-aware Assistant, configure AI providers, read-only file search and the AI operator UI. Use when composing AI capabilities or diagnosing their provider and storage choices.
---

# Monica AI integration

Choose conversational runs, file access and agent tool exposure separately.

| Task | Read |
| --- | --- |
| Configure AI providers, stream chat sessions, manage history/attachments, or update runtime settings | [Chat and providers](references/chat-and-providers.md) |
| Embed Assistant in Product or Console, provide page context, link evidence and review actions | [Embedded Assistant](references/assistant.md) |
| Expose full chat and administration pages or configure their authorization | [AI workbench](references/ai-workbench.md) |
| Search documents and read selected lines from approved folders | [Read-only file access](references/runtime-skills.md#register-class-skills-file-skills-and-read-only-roots) |
| Control read-only and full access, require approval, or delegate a tool for one conversation | [Chat tool access](references/tool-publication.md#control-chat-tool-access) |
| Make class or file skills available inside an agent | [Runtime skills](references/runtime-skills.md) |
| Publish Command, Query and Resource operations, framework tools or class skills, inspect a manifest or compare releases | [Tool publication](references/tool-publication.md) |
| Host MCP servers or connect external HTTP MCP clients | [MCP](references/mcp.md) |

For shell hosting, use `$monica-infra-ui`; for shared JSON/Markdown viewers, use `$monica-ui-components`. For implementing Monica modules, use `$monica-framework`, then `$monica-development`.
