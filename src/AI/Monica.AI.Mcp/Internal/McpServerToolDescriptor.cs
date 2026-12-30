using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace Monica.AI.Mcp.Internal;

internal sealed record McpServerToolDescriptor(
    string Name,
    string Description,
    McpServerTool SdkTool,
    AITool? AgentTool,
    string? Permission,
    string? SkillName);
