using Microsoft.Extensions.Options;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Clock;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Entity.Abstractions.Auditing;
using Monica.Repository.Entity.Utils;

namespace Monica.Repository.Entity.Services;

/// <summary>
/// Stamps entities from the scoped identity and configured clock. Imported creation and deletion
/// values take precedence. Modification metadata always identifies the current save.
/// </summary>
public sealed class AuditPropertySetter(
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IOptions<ModuleClockOption> clockOptions) : IAuditPropertySetter
{
    private DateTime Now()
    {
        var utc = timeProvider.GetUtcNow().UtcDateTime;
        return clockOptions.Value.LocalTimeZone?.GetTimeZoneInfo() is { } zone
            ? TimeZoneInfo.ConvertTimeFromUtc(utc, zone)
            : utc;
    }

    /// <inheritdoc />
    public void SetCreationProperties(object targetObject)
    {
        if (targetObject is IHasCreationTime { CreationTime: var created } && created == default)
            ObjectHelper.Set(targetObject, nameof(IHasCreationTime.CreationTime), Now());

        if (targetObject is not IHasCreator { CreatorId: null or "" }) return;
        if (targetObject is IHasCreatorName named) named.Creator = currentUser.Username;
        ObjectHelper.Set(targetObject, nameof(IHasCreator.CreatorId), currentUser.Id);
    }

    /// <inheritdoc />
    public void SetModificationProperties(object targetObject)
    {
        if (targetObject is IHasModificationTime)
            ObjectHelper.Set(targetObject, nameof(IHasModificationTime.LastModificationTime), Now());

        if (targetObject is not IHasLastModifier) return;
        if (targetObject is IHasLastModifierName named) named.LastModifier = currentUser.Username;
        ObjectHelper.Set(targetObject, nameof(IHasLastModifier.LastModifierId), currentUser.Id);
    }

    /// <inheritdoc />
    public void SetDeletionProperties(object targetObject)
    {
        if (targetObject is IHasDeletionTime { DeletionTime: null })
            ObjectHelper.Set(targetObject, nameof(IHasDeletionTime.DeletionTime), Now());

        if (targetObject is not IHasDeleter { DeleterId: null or "" }) return;
        if (targetObject is IHasDeleterName named) named.Deleter = currentUser.Username;
        ObjectHelper.Set(targetObject, nameof(IHasDeleter.DeleterId), currentUser.Id);
    }

    /// <inheritdoc />
    public void IncrementEntityVersionProperty(object targetObject)
    {
        if (targetObject is IHasEntityVersion versioned)
            ObjectHelper.Set(targetObject, nameof(IHasEntityVersion.EntityVersion), versioned.EntityVersion + 1);
    }
}
