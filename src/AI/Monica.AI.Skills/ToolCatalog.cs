using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Abstractions;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Execution;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Skills;
using Monica.Core.Skills.Annotations;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills.Internal;
using Monica.AI.Skills.Internal.ModuleCatalog;

namespace Monica.AI.Skills;

internal sealed record RegisteredToolSources(Type[] Types);
internal sealed record PublishedTool(ToolManifestEntry Entry, AIFunction Function, string? SkillName = null);
internal sealed record Publication(ToolManifest Manifest, IReadOnlyList<PublishedTool> Tools,
    IReadOnlyList<RuntimeSkill> Skills);

internal sealed class ToolCatalog(
    IServiceProvider services, RegisteredToolSources sources, ILoadedModuleCatalog modules,
    IPermissionCatalog permissions, IXmlDocumentationService docs, IServiceScopeFactory scopes,
    IOptionsMonitor<AgentCapabilityState> state, ILogger<ToolCatalog> logger,
    IApplicationModel? model = null, IJsonSerializerOptionsProvider? json = null)
{
    private readonly JsonSerializerOptions _serializer = json?.SerializerOptions ?? JsonSerializerOptions.Web;
    private readonly ConcurrentDictionary<(string Id, string Client), AIFunction> _operations = new();
    private readonly Lazy<IReadOnlyList<(string Group, ToolMethod Method)>> _facades = new(() =>
        sources.Types.SelectMany(type => ToolMethod.Discover(type, null, json?.SerializerOptions, docs)
            .Select(method => (type.GetCustomAttribute<SkillSourceAttribute>()!.Name, method))).ToArray());

    private IReadOnlyList<RuntimeSkill>? _skills;
    internal IReadOnlyList<RuntimeSkill> Skills => LazyInitializer.EnsureInitialized(ref _skills, () =>
    {
        var loaded = modules.GetLoadedModuleTypes();
        var entries = services.GetServices<Skill>().OrderBy(skill => skill.Definition.Name, StringComparer.Ordinal)
            .Select(skill => new RuntimeSkill(skill, loaded, docs, this)).ToArray();
        var duplicate = entries.GroupBy(e => e.Skill.Definition.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"Duplicate skill name '{duplicate.Key}'.");
        foreach (var entry in entries.Where(e => e.DisabledReason is not null))
            logger.LogDebug("Skipping skill {SkillName}: {Reason}", entry.Skill.Definition.Name, entry.DisabledReason);
        return entries;
    });

    internal AIFunction Bind(AIFunction function, string endpoint, string id, string name, string? skill = null,
        string? server = null) => new ScopedTool(function, endpoint, id, name, skill, server, scopes, state, logger);

    internal Publication Compose(string endpoint, ToolSelection selection, bool mcp)
    {
        List<ToolManifestEntry> entries = [];
        List<PublishedTool> published = [];
        List<RuntimeSkill> selectedSkills = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var server = mcp ? endpoint : null;

        void Add(ToolManifestEntry entry, Func<AIFunction> create, string? skill = null)
        {
            if (entry.Disposition == ToolDisposition.Published)
            {
                if (selection.Excluded.Contains(entry.Id) || selection.Excluded.Contains(entry.Name))
                    entry = entry with { Disposition = ToolDisposition.Excluded };
                else if ((entry.Traits & selection.ExcludedTraits) != 0)
                    entry = entry with { Disposition = ToolDisposition.ExcludedByTrait };
            }
            if (entry.Disposition == ToolDisposition.Published)
            {
                if (!ids.Add(entry.Id) || !names.Add(entry.Name))
                    throw new InvalidOperationException($"Duplicate tool ID or name '{entry.Id}' / '{entry.Name}' at '{endpoint}'.");
                var function = create();
                entry = entry with { InputSchema = function.JsonSchema, OutputSchema = function.ReturnJsonSchema,
                    Description = function.Description };
                published.Add(new(entry, Bind(function, endpoint, entry.Id, entry.Name, skill, server), skill));
            }
            entries.Add(entry);
        }

        foreach (var item in Skills)
        {
            var skill = item.Skill;
            var group = skill.Definition.Name;
            var disposition = !selection.Skills.Any(include => include(skill)) ? ToolDisposition.NotSelected
                : !skill.IsEnabled ? ToolDisposition.Disabled
                : item.DisabledReason is not null ? ToolDisposition.MissingModule : ToolDisposition.Published;
            if (disposition == ToolDisposition.Published) selectedSkills.Add(item);
            foreach (var method in item.Tools)
            {
                var permission = ResolvePermission(method, required: false);
                var entry = DescribeMethod(group, method, permission, ToolOrigin.Skill, disposition);
                Add(entry, () => method.Function, group);
            }
        }

        foreach (var (group, method) in _facades.Value)
        {
            var permission = ResolvePermission(method, required: true)!;
            var selected = selection.Framework.Any(include => include(permission));
            var entry = DescribeMethod(group, method, permission, ToolOrigin.Facade,
                selected ? ToolDisposition.Published : ToolDisposition.NotSelected);
            Add(entry, () => method.Function);
        }

        if (selection.Application.Count > 0 &&
            !services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IApplicationApiInvoker)))
            throw new InvalidOperationException($"'{endpoint}' requires AddApplicationInvocation for application tools.");
        if ((selection.Operations.Count > 0 || selection.Application.Count > 0) && model is null)
            throw new InvalidOperationException($"'{endpoint}' includes operations but no application model is registered.");
        if (model is not null)
        {
            foreach (var op in model.Operations.Values)
            {
                var clients = selection.Operations.Where(rule => rule.Match(op)).Select(rule => rule.Client)
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (selection.Application.Any(match => match(op)))
                {
                    if (clients.Length > 0)
                        throw new InvalidOperationException($"'{op.OperationId}' selects both application and HTTP invocation at '{endpoint}'.");
                    var alias = Alias(op.OperationId);
                    var status = op.ContractMethod is null ? ToolDisposition.NoApplicationContract
                        : op.InternalRpcBinding is null && (op.Binding is null ||
                            op.RequiredRole is not null && !model.IsRoleActive(op.RoleId)) ? ToolDisposition.InactiveRole
                        : ApplicationOperationTool.Classify(op);
                    Add(new ToolManifestEntry(op.OperationId, alias, ToolOrigin.Operation, op.DomainId,
                        op.MethodName, status, op.RoleId, ReadOnly: IsReadOnly(op.Intent)),
                        () => ApplicationOperationTool.Create(op, alias, _serializer, docs));
                    continue;
                }
                var binding = op.PublicHttpBinding;
                var disposition = clients.Length == 0 ? ToolDisposition.NotSelected
                    : binding is null ? ToolDisposition.NoPublicBinding
                    : !model.IsRoleActive(op.RoleId) ? ToolDisposition.InactiveRole
                    : HttpOperationTool.Classify(op);
                if (clients.Length > 1 && disposition == ToolDisposition.Published)
                    throw new InvalidOperationException($"'{op.OperationId}' selects multiple HTTP clients at '{endpoint}'.");
                var name = Alias(op.OperationId);
                var entry = new ToolManifestEntry(op.OperationId, name, ToolOrigin.Operation, op.DomainId,
                    op.MethodName, disposition, op.RoleId, ReadOnly: IsReadOnly(op.Intent),
                    Client: clients.FirstOrDefault(), Route: binding is null ? null : $"{binding.Method} {binding.Route}");
                Add(entry, () => _operations.GetOrAdd((op.OperationId, clients[0]),
                    _ => new HttpOperationTool(op, name, clients[0], _serializer, docs)));
            }
        }
        return new(new(endpoint, entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray()),
            published.OrderBy(t => t.Entry.Name, StringComparer.Ordinal).ToArray(), selectedSkills);
    }

    internal static bool? IsReadOnly(OperationIntent intent) => intent switch
    {
        OperationIntent.Query => true,
        OperationIntent.Command => false,
        _ => null
    };

    private PermissionDefinition? ResolvePermission(ToolMethod tool, bool required)
    {
        if (tool.Permission is null && !required) return null;
        if (tool.Permission is not null && permissions.TryGet(tool.Permission, out var definition)) return definition;
        throw new InvalidOperationException($"Tool '{tool.Method.DeclaringType}.{tool.Method.Name}' needs a registered permission.");
    }

    private static ToolManifestEntry DescribeMethod(string owner, ToolMethod method, PermissionDefinition? permission,
        ToolOrigin origin, ToolDisposition disposition)
    {
        var id = $"{owner}.{method.Name}";
        return new(id, Alias(id), origin, owner, $"{method.Method.DeclaringType?.FullName}.{method.Method.Name}",
            disposition, Permission: permission?.Name, Traits: permission?.Traits ?? PermissionTraits.None,
            ReadOnly: permission is null ? null : permission.Effect == PermissionEffect.Read);
    }

    internal static string Alias(string id) => SkillToolNameHelper.DeriveName(id).Replace('-', '_');
}
