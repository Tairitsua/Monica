using Monica.Core.ObservableInstance.Models;

namespace Monica.Core.UI.ObservableInstance.Models;

/// <summary>One passive resource inventory reading. Detailed events are requested separately for exception search.</summary>
public sealed record ObservableInstanceCapture(DateTime ReadAt, IReadOnlyList<ObservableInstanceSnapshot> Instances)
{
    /// <summary>Number of retained events without reading any detail text.</summary>
    public int RetainedExceptions => Instances.Sum(i => i.Window?.Retained ?? 0);
    /// <summary>Total events observed during the reported registration windows.</summary>
    public long LifetimeExceptions => Instances.Sum(i => i.Window?.Total ?? 0);
    /// <summary>Services that have not reported a health verdict.</summary>
    public int UnknownCount => Instances.Count(i => i.Resource.Health == RuntimeResourceHealth.Unknown);
}
