using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Monica.Repository.Persistence.Models;

/// <summary>A changed entry with its original operation kind, available to explicit save policies.</summary>
public sealed record PersistenceChange(EntityEntry Entry, PersistenceChangeKind Kind);
