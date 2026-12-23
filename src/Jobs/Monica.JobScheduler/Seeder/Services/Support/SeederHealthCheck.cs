using Microsoft.Extensions.Diagnostics.HealthChecks;
using Monica.JobScheduler.Seeder.Abstractions;
using Monica.JobScheduler.Seeder.Models;

namespace Monica.JobScheduler.Seeder.Services.Support;

internal sealed class SeederHealthCheck(ISeederState seederState) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = seederState.GetSnapshot();
        var data = new Dictionary<string, object>
        {
            ["total"] = snapshot.Seeders.Length,
            ["requiredUnsuccessful"] = snapshot.RequiredUnsuccessfulCount,
            ["optionalUnsuccessful"] = snapshot.OptionalUnsuccessfulCount,
            ["unsuccessful"] = snapshot.UnsuccessfulCount,
            ["completed"] = snapshot.IsCompleted,
            ["runStatus"] = snapshot.Status.ToString(),
            ["readinessStatus"] = snapshot.ReadinessStatus.ToString()
        };

        if (snapshot.FailFastTriggerSeederTypeName is not null)
        {
            data["failFastTrigger"] = snapshot.FailFastTriggerSeederTypeName;
        }

        if (snapshot.ReadinessStatus == SeederReadinessStatus.Unhealthy)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                $"{snapshot.RequiredUnsuccessfulCount} required automatic seeders have yet to initialize.",
                data: data));
        }

        if (snapshot.ReadinessStatus == SeederReadinessStatus.Degraded)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                $"{snapshot.UnsuccessfulCount} latest seeder executions failed, were blocked, or were cancelled.",
                data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy(
            "All required automatic initializations are satisfied.",
            data));
    }
}
