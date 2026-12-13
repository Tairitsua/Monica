using Monica.Repository.Persistence.Services;
using Monica.Testing.Hosting;

namespace Monica.Testing.Persistence;

/// <summary>Resolves repository contexts from an existing test scope.</summary>
public static class MonicaTestScopeExtensions
{
    /// <summary>Returns the scoped context shared with repository injection. The scope owns its lifetime.</summary>
    public static Task<TDbContext> GetDbContextAsync<TDbContext>(this MonicaTestScope scope)
        where TDbContext : RepositoryDbContext<TDbContext>
        => Task.FromResult(scope.Resolve<TDbContext>());
}
