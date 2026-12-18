using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Clock;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Services.Support;

namespace Monica.Repository.Persistence.Services;

internal static class PersistencePolicies
{
    public static IReadOnlyList<PersistenceChange> Apply(
        DbContext context, IServiceProvider services, IEnumerable<IPersistencePolicy> extensions)
    {
        if (context.ChangeTracker.AutoDetectChangesEnabled) context.ChangeTracker.DetectChanges();
        ResolveDeferredCascades(context.ChangeTracker);
        var entries = context.ChangeTracker.Entries().ToArray();
        PreserveSoftDeletedDependents(entries);
        var changes = entries.Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(entry => new PersistenceChange(entry, entry.State switch
            {
                EntityState.Added => PersistenceChangeKind.Created,
                EntityState.Deleted => PersistenceChangeKind.Deleted,
                _ when entry.Entity is IHasSoftDelete { IsDeleted: true }
                    && !entry.Property(nameof(IHasSoftDelete.IsDeleted)).OriginalValue!.Equals(true) => PersistenceChangeKind.Deleted,
                _ => PersistenceChangeKind.Updated
            })).ToArray();

        AuditStamp? stamp = null;
        foreach (var change in changes)
        {
            var entry = change.Entry;
            if (change.Kind == PersistenceChangeKind.Created && entry.Metadata.FindPrimaryKey() is { } key)
                foreach (var property in key.Properties)
                    ApplicationKeyValidation.Validate(property, entry.Property(property.Name).CurrentValue, entry.Property(property.Name).IsTemporary);
            if (entry.State == EntityState.Deleted && entry.Entity is IHasSoftDelete)
            {
                // Deletion wins over unflushed scalar edits; retained owned data is restored below.
                entry.CurrentValues.SetValues(entry.OriginalValues);
                entry.State = EntityState.Unchanged;
                Set(entry, nameof(IHasSoftDelete.IsDeleted), true);
            }

            if (entry.State == EntityState.Deleted) continue;

            if (entry.Entity is IAuditedEntity audited)
            {
                // A callback can change private scalar properties even with automatic detection disabled.
                var before = SnapshotForUpdate(entry);
                audited.ApplyAudit(change.Kind, stamp ??= CaptureAudit(services));
                MarkPolicyChanges(entry, before);
            }

            if (entry.Entity is IHasConcurrencyStamp concurrency)
            {
                if (change.Kind != PersistenceChangeKind.Created || string.IsNullOrEmpty(concurrency.ConcurrencyStamp))
                    Set(entry, nameof(IHasConcurrencyStamp.ConcurrencyStamp), Guid.NewGuid().ToString("N"));
                // OriginalValue remains EF's load-time token, including across repeated successful flushes.
            }
        }

        foreach (var extension in extensions)
        {
            var before = changes.Select(x => SnapshotForUpdate(x.Entry)).ToArray();
            extension.Apply(context, changes);
            for (var i = 0; i < changes.Length; i++) MarkPolicyChanges(changes[i].Entry, before[i]);
        }
        return changes;
    }

    internal static AuditStamp CaptureAudit(IServiceProvider services)
    {
        var utc = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var zone = services.GetRequiredService<IOptions<ModuleClockOption>>().Value.LocalTimeZone;
        var user = services.GetService<ICurrentUser>();
        return new AuditStamp(zone is { } local ? TimeZoneInfo.ConvertTimeFromUtc(utc, local.GetTimeZoneInfo()) : utc,
            user?.Id, user?.Username);
    }

    private static void ResolveDeferredCascades(ChangeTracker tracker)
    {
        if (tracker.CascadeDeleteTiming != CascadeTiming.OnSaveChanges
            && tracker.DeleteOrphansTiming != CascadeTiming.OnSaveChanges) return;

        // CascadeChanges forces both kinds of cascade, including those explicitly disabled by Never.
        // Resolve deferred changes before capturing policies without silently overriding that protection.
        if (tracker.CascadeDeleteTiming == CascadeTiming.Never
            || tracker.DeleteOrphansTiming == CascadeTiming.Never)
            throw new NotSupportedException(
                "Save policies cannot combine OnSaveChanges and Never cascade timing. Use Immediate for the enabled cascade behavior.");

        tracker.CascadeChanges();
    }

    private static PropertyValues? SnapshotForUpdate(EntityEntry entry)
        => entry.State is EntityState.Added or EntityState.Deleted ? null : entry.CurrentValues.Clone();

    private static void MarkPolicyChanges(EntityEntry entry, PropertyValues? before)
    {
        if (before is null) return;
        foreach (var property in entry.Properties)
            if (!Equals(before[property.Metadata.Name], property.CurrentValue))
                property.IsModified = true;
    }

    private static void Set(EntityEntry entry, string property, object value)
    {
        entry.Property(property).CurrentValue = value;
        if (entry.State != EntityState.Added) entry.Property(property).IsModified = true;
    }

    private static void PreserveSoftDeletedDependents(EntityEntry[] entries)
    {
        var retained = entries.Where(x => x.State == EntityState.Deleted && x.Entity is IHasSoftDelete).ToHashSet();
        var changed = retained.Count != 0;
        while (changed)
        {
            changed = false;
            foreach (var dependent in entries.Where(x => x.State != EntityState.Detached && !retained.Contains(x)))
            {
                foreach (var foreignKey in dependent.Metadata.GetForeignKeys())
                {
                    var principal = retained.FirstOrDefault(x => foreignKey.PrincipalEntityType.IsAssignableFrom(x.Metadata)
                        && foreignKey.Properties.Select(p => dependent.Property(p.Name).OriginalValue)
                            .SequenceEqual(foreignKey.PrincipalKey.Properties.Select(p => x.Property(p.Name).OriginalValue)));
                    if (principal is null) continue;
                    if (!foreignKey.IsOwnership)
                    {
                        if (dependent.State == EntityState.Deleted)
                            throw new InvalidOperationException("Soft deletion cannot cascade a physical delete to another aggregate. Configure Restrict and delete explicitly.");
                        continue;
                    }
                    retained.Add(dependent);
                    if (dependent.State == EntityState.Added)
                        dependent.State = EntityState.Detached;
                    else
                    {
                        dependent.CurrentValues.SetValues(dependent.OriginalValues);
                        dependent.State = EntityState.Unchanged;
                    }
                    changed = true;
                    break;
                }
            }
        }
    }
}
