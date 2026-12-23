using Monica.JobScheduler.Models.Operations;

namespace Monica.JobScheduler.UI.Support;

/// <summary>Classifies retained coordination evidence against its store observation, independently of cycle readiness.</summary>
internal static class SchedulerCoordinationPresentation
{
    internal static string? Owner(JobCoordinatorSummary row) => row.CoordinatorKey.StartsWith("owner:", StringComparison.Ordinal)
        ? row.CoordinatorKey[6..] : null;

    internal static string State(JobCoordinatorSummary row, JobSchedulerRuntimeOverview overview) =>
        row.ExpiresAtUtc <= overview.Coordination!.ObservedAtUtc ? "expired"
            : row.WorkerInstanceId == overview.Configuration.WorkerInstanceId ? "active" : "standby";

    internal static string Role(string state) => state == "active" ? "info" : state == "expired" ? "warning" : "neutral";

    internal static (string State, int Count) OwnerDuty(JobSchedulerRuntimeOverview overview)
    {
        if (!overview.Configuration.AutonomousWork) return ("manual", 0);
        if (overview.Configuration.OwnerKeys.Count == 0) return ("none", 0);
        return overview.LocalPlane.SchedulingReady
            ? ("active", overview.Configuration.OwnerKeys.Count)
            : ("unobserved", 0);
    }

    internal static string MaintenanceDuty(JobSchedulerRuntimeOverview overview)
    {
        if (!overview.Configuration.AutonomousWork) return "manual";
        var row = overview.Coordination?.Coordinators.FirstOrDefault(row => row.CoordinatorKey == "maintenance");
        return row is null ? "unobserved" : State(row, overview);
    }
}
