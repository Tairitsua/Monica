using Monica.JobScheduler.Models.Operations;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Classifies the scope maintenance grant at its store observation, independently of local readiness.</summary>
internal static class SchedulerCoordinationPresentation
{
    internal static JobCoordinatorSummary? MaintenanceGrant(JobSchedulerRuntimeOverview overview) =>
        overview.Configuration.AutonomousWork
            ? overview.Coordination?.Coordinators.FirstOrDefault(row => row.CoordinatorKey == "maintenance")
            : null;

    internal static string MaintenanceDuty(JobSchedulerRuntimeOverview overview)
    {
        if (!overview.Configuration.AutonomousWork) return "manual";
        if (MaintenanceGrant(overview) is not { } grant) return "unobserved";
        if (grant.ExpiresAtUtc <= overview.Coordination!.ObservedAtUtc) return "expired";
        return grant.WorkerInstanceId == overview.Configuration.WorkerInstanceId ? "active" : "standby";
    }

    internal static bool RequiresAttention(JobSchedulerRuntimeOverview overview) =>
        overview.LocalPlane.BlockedSlots > 0 || !overview.LocalPlane.WorkerReady ||
        overview.Configuration.AutonomousWork && !overview.LocalPlane.SchedulingReady ||
        MaintenanceDuty(overview) == "expired";
}
