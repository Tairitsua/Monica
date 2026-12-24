namespace Monica.Core.ObservableInstance.Models;

/// <summary>Identity of the exact registration inspected, including across same-name replacements.</summary>
public sealed record ObservableInstanceReference(string InstanceId, string RegistrationId);

/// <summary>Current owner facts with optional, separately captured evidence. A null window means capture is disabled.</summary>
public sealed record ObservableInstanceSnapshot(RuntimeResource Resource, ExceptionWindow? Window, DateTime CapturedAt)
{
    /// <summary>Identity to supply for inspection and clearing.</summary>
    public ObservableInstanceReference Identity => new(Resource.InstanceId, Resource.RegistrationId);
}
