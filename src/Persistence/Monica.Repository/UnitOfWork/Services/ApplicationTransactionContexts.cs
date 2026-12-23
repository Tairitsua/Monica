using System.Collections.Frozen;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Execution;
using Monica.Modules;
using Monica.Repository.Persistence.Models;

namespace Monica.Repository.UnitOfWork.Services;

/// <summary>Freezes operation-owned default contexts without coupling persistence to process placement.</summary>
internal sealed class ApplicationTransactionContexts
{
    private readonly IApplicationModel? _model;
    private readonly FrozenDictionary<string, Type[]> _contexts;

    public ApplicationTransactionContexts(IApplicationModel? model, IReadOnlyDictionary<string, Type> contexts,
        IEnumerable<RepositoryDbContextRegistration> registrations)
    {
        _model = model;
        var defaults = new Dictionary<string, Type[]>(StringComparer.Ordinal);
        var registered = registrations.ToLookup(r => r.AssemblyName, StringComparer.Ordinal);
        foreach (var (domain, context) in contexts)
        {
            if (model is null || !model.Domains.TryGetValue(domain, out var owner))
                throw new InvalidOperationException($"Transaction default '{domain}' requires a declared domain in AddApplicationModel.");
            if (!typeof(DbContext).IsAssignableFrom(context) || context.IsAbstract || context.ContainsGenericParameters)
                throw new InvalidOperationException($"Transaction default for '{domain}' is not a concrete DbContext.");
            if (context.Assembly.GetName().Name != owner.AssemblyName)
                throw new InvalidOperationException($"Transaction context '{context}' is not owned by domain '{domain}'.");
            if (!registered[owner.AssemblyName].Any(r => r.DbContextType == context))
                throw new InvalidOperationException($"Transaction default '{context}' for domain '{domain}' requires AddRepository().AddDbContext<{context.Name}>(...).");
            defaults.Add(domain, [context]);
        }

        if (model is not null)
        {
            foreach (var domain in model.Domains.Values)
            {
                if (defaults.ContainsKey(domain.Id)) continue;
                var candidates = registered[domain.AssemblyName].Where(r => r.ProviderType == DbContextProviderType.UnitOfWork)
                    .Select(r => r.DbContextType).Distinct().ToArray();
                if (candidates.Length > 0) defaults.Add(domain.Id, candidates);
            }
        }
        _contexts = defaults.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public IReadOnlyList<Type>? Select(ExecutionDescriptor descriptor)
    {
        if (_model is null) return null;
        string? domain;
        if (descriptor.Point == ApplicationExecutionPoints.Operation)
        {
            var operation = _model.GetOperation(descriptor.OperationKey);
            if (operation.Binding?.ImplementationType != descriptor.ComponentType)
                throw new InvalidOperationException($"Execution component does not own operation '{descriptor.OperationKey}'.");
            domain = operation.DomainId;
        }
        else
        {
            var assembly = descriptor.ComponentType.Assembly;
            domain = _model.FindRole(assembly)?.DomainId ?? assembly.GetCustomAttribute<ApplicationDomainAttribute>()?.DomainId;
        }
        if (domain is null || !_contexts.TryGetValue(domain, out var contexts)) return [];
        if (contexts.Length == 1) return contexts;
        if (descriptor.TransactionMode == ExecutionTransactionMode.Inherit) return [];
        throw new InvalidOperationException($"Domain '{domain}' has multiple UnitOfWork contexts: {string.Join(", ", contexts.Select(type => type.Name))}. " +
            "Select the primary with AddUnitOfWork(options => options.ForDomain(...)) or set ExecutionTransaction.DbContextTypes on the operation.");
    }
}
