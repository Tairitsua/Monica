using System.Linq.Expressions;
using System.Reflection;
using Monica.WebApi.ModelQuery.Exceptions;

namespace Monica.WebApi.AutoControllers.Services.Support;

internal static class QueryableSorting
{
    internal static IQueryable<T> ApplySorting<T>(IQueryable<T> source, string sorting)
    {
        var parameter = Expression.Parameter(typeof(T), "row");
        var first = true;
        foreach (var (path, descending) in ParseClauses(sorting))
        {
            Expression member = parameter;
            foreach (var segment in path.Split('.'))
            {
                var matches = member.Type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .Where(property => property.Name.Equals(segment, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1 || matches[0].GetMethod is not { IsPublic: true } || matches[0].GetIndexParameters().Length != 0)
                    throw new ModelQueryNormalizationException($"Invalid sorting property path: '{path}'.",
                        $"Property '{segment}' must resolve to one public readable instance property on {member.Type}.");
                member = Expression.Property(member, matches[0]);
            }

            var method = first
                ? (descending ? nameof(Queryable.OrderByDescending) : nameof(Queryable.OrderBy))
                : (descending ? nameof(Queryable.ThenByDescending) : nameof(Queryable.ThenBy));
            var selector = Expression.Lambda(member, parameter);
            source = source.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), method, [typeof(T), member.Type],
                source.Expression, Expression.Quote(selector)));
            first = false;
        }
        return source;
    }

    internal static IEnumerable<(string Path, bool Descending)> ParseClauses(string sorting)
    {
        foreach (var clause in sorting.Split(','))
        {
            var parts = clause.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is < 1 or > 2 || parts[0].Split('.').Any(string.IsNullOrEmpty))
                throw InvalidClause(clause);

            var direction = parts.Length == 1 ? "asc" : parts[1].ToLowerInvariant();
            if (direction is not ("asc" or "ascending" or "desc" or "descending"))
                throw InvalidClause(clause);
            yield return (parts[0], direction is "desc" or "descending");
        }
    }

    private static ModelQueryNormalizationException InvalidClause(string clause) =>
        new($"Invalid sorting clause: '{clause}'.", "Use a property path followed by an optional asc or desc direction.");
}
