---
name: monica-infra-ai
description: Configure and use Monica AI providers, chat, read-only file search, runtime skills, MCP, and the AI operator UI in an application. Use when composing AI capabilities or diagnosing their provider and storage choices.
---

# Monica AI integration

Choose conversational runs, file access and agent tool exposure separately.

| Task | Read |
| --- | --- |
| Configure AI providers, stream chat sessions, manage history/attachments, or update runtime settings | [Chat and providers](references/chat-and-providers.md) |
| Expose the AI Assistant and administration UI or configure its authorization | [AI workbench](references/ai-workbench.md) |
| Search documents and read selected lines from approved folders | [Read-only file access](references/runtime-skills.md#register-class-skills-file-skills-and-read-only-roots) |
| Make class or file skills available inside an agent | [Runtime skills](references/runtime-skills.md) |
| Host MCP servers or connect external HTTP MCP clients | [MCP](references/mcp.md) |

For shell hosting, use `$monica-infra-ui`; for shared JSON/Markdown viewers, use `$monica-ui-components`. For implementing Monica modules, use `$monica-framework`, then `$monica-development`.
