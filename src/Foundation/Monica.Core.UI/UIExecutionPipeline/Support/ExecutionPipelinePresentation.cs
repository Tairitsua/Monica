using Monica.Core.Execution.Models;
using Monica.UI.Icons;

namespace Monica.Core.UI.UIExecutionPipeline.Support;

internal static class ExecutionPipelinePresentation
{
    public static string GetStatusIcon(ExecutionPipelinePlanStatus status) => status switch
    {
        ExecutionPipelinePlanStatus.Building => MoIcons.Pending,
        ExecutionPipelinePlanStatus.Ready => MoIcons.Success,
        ExecutionPipelinePlanStatus.Faulted => MoIcons.Error,
        _ => MoIcons.Help
    };
}
