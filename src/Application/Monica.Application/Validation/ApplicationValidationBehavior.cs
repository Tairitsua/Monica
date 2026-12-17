using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;

namespace Monica.Application.Validation;

/// <summary>Validates the same input graph for local calls and HTTP requests before opening a transaction.</summary>
public sealed class ApplicationValidationBehavior<TInput, TResult>(IServiceProvider services)
    : IExecutionBehavior<TInput, TResult>
{
    /// <inheritdoc />
    public Task<TResult> ExecuteAsync(ExecutionContext<TInput> context, ExecutionDelegate<TResult> next)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        if (context.Features.TryGet<OperationInput>(out var input))
            OperationInputValidator.Validate(input.Value, services);
        return next();
    }
}

internal static class OperationInputValidator
{
    private sealed record Field(PropertyInfo Property, string Name, bool Traverse);
    private static readonly ConcurrentDictionary<Type, Field[]> Plans = new();

    internal static void Validate(object input, IServiceProvider services)
    {
        var errors = new List<ValidationResult>();
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Visit(input, "");
        if (errors.Count > 0) throw new RequestValidationException(errors);

        void Visit(object? value, string path)
        {
            if (value is null or string or byte[] or IFormFile or Stream || !ancestors.Add(value)) return;
            try
            {
                if (value is IDictionary dictionary)
                {
                    foreach (DictionaryEntry pair in dictionary) Visit(pair.Value, $"{path}[{pair.Key}]");
                    return;
                }
                if (value is IEnumerable items)
                {
                    var index = 0;
                    foreach (var item in items) Visit(item, $"{path}[{index++}]");
                    return;
                }
                var type = value.GetType();
                if (IsLeaf(type)) return;
                var fields = Plans.GetOrAdd(type, CreatePlan);
                var failures = new List<ValidationResult>();
                Validator.TryValidateObject(value, new ValidationContext(value, services, null), failures, true);
                foreach (var failure in failures)
                {
                    var names = failure.MemberNames.DefaultIfEmpty("").Select(name =>
                    {
                        if (name.Length == 0) return path;
                        var field = Array.Find(fields, f => f.Property.Name == name);
                        return Join(path, field?.Name ?? name);
                    });
                    errors.Add(new ValidationResult(failure.ErrorMessage, names.ToArray()));
                }
                foreach (var field in fields)
                    if (field.Traverse) Visit(field.Property.GetValue(value), Join(path, field.Name));
            }
            finally
            {
                ancestors.Remove(value);
            }
        }
    }

    private static string Join(string parent, string member) => parent.Length == 0 ? member : $"{parent}.{member}";

    private static bool IsLeaf(Type type) =>
        type == typeof(string) || type == typeof(byte[]) || type.IsPrimitive || type.IsEnum ||
        type == typeof(decimal) || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
        type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan) ||
        type == typeof(JsonElement) || type == typeof(JsonDocument) || type == typeof(Uri);

    private static Field[] CreatePlan(Type type) => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
        .Select(p => new Field(p, p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name),
            !IsLeaf(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType)
                && p.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always))
        .ToArray();
}
