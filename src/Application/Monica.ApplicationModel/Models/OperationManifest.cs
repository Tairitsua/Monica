using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Authorization;
using Monica.Core.Execution;

namespace Monica.ApplicationModel.Models;

/// <summary>Projects compiled application methods into a deterministic, deployment-independent build artifact.</summary>
public static class OperationManifest
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Exports <c>operation-manifest.json</c> beside the host when invoked with the single <c>--operation-manifest</c> argument.</summary>
    /// <remarks>Call before creating the host. No services are resolved and no application configuration is read.</remarks>
    public static bool TryExport<TManifest>(string[] args) where TManifest : IApplicationManifest, new()
    {
        if (args is not ["--operation-manifest"]) return false;
        var output = Path.Combine(AppContext.BaseDirectory, "operation-manifest.json");
        var json = Serialize(new TManifest());
        if (!File.Exists(output) || File.ReadAllText(output) != json)
            File.WriteAllText(output, json);
        return true;
    }

    /// <summary>Serializes the local implementation inventory and referenced contracts, including remote-only calls.</summary>
    public static string Serialize(IApplicationManifest manifest)
    {
        var calls = manifest.Dependencies.ToLookup(d => d.OperationId, StringComparer.Ordinal);
        var operations = manifest.Operations.OrderBy(operation => operation.OperationId, StringComparer.Ordinal)
            .Select(operation =>
            {
                var declaration = operation.Declaration;
                var implementation = operation.Binding?.Method;
                var sources = new MemberInfo?[] { declaration.DeclaringType, declaration, implementation?.DeclaringType, implementation }
                    .OfType<MemberInfo>().Distinct().ToArray();
                var attributes = sources.SelectMany(member => member.GetCustomAttributes(inherit: true)).ToArray();
                var transaction = implementation?.GetCustomAttribute<ExecutionTransactionAttribute>()
                    ?? declaration.GetCustomAttribute<ExecutionTransactionAttribute>();
                return new
                {
                    operation.OperationId,
                    operation.DomainId,
                    operation.RoleId,
                    Contract = Symbol(operation.ContractMethod),
                    Implementation = Symbol(implementation),
                    Parameters = declaration.GetParameters().Select(p => new
                    {
                        p.Name,
                        Type = TypeName(p.ParameterType),
                        Source = p.ParameterType == typeof(CancellationToken) ? "CancellationToken"
                            : operation.HttpBinding?.ParameterSources[p.Position].ToString() ?? "Local"
                    }),
                    Result = TypeName(declaration.ReturnType),
                    operation.Intent,
                    operation.Placement,
                    operation.Exposure,
                    HttpBinding = operation.HttpBinding is { } http
                        ? new { http.Method, http.Route, http.TransportBindingId, http.Binding }
                        : null,
                    Transaction = new
                    {
                        Mode = transaction?.Mode ?? (operation.Intent == OperationIntent.Command
                            ? ExecutionTransactionMode.Automatic : ExecutionTransactionMode.None),
                        Isolation = transaction?.IsolationLevel ?? System.Data.IsolationLevel.Unspecified,
                        Contexts = (transaction?.DbContextTypes ?? []).Select(TypeName).Order(StringComparer.Ordinal)
                    },
                    Authorization = new
                    {
                        AllowAnonymous = attributes.OfType<IAllowAnonymous>().Any(),
                        Policies = attributes.OfType<IAuthorizeData>().Select(data => new
                        {
                            Permission = (data as RequirePermissionAttribute)?.Permission,
                            data.Policy, data.Roles, data.AuthenticationSchemes
                        }).OrderBy(data => data.Policy, StringComparer.Ordinal)
                          .ThenBy(data => data.Permission, StringComparer.Ordinal)
                          .ThenBy(data => data.Roles, StringComparer.Ordinal)
                          .ThenBy(data => data.AuthenticationSchemes, StringComparer.Ordinal)
                    },
                    Requirements = attributes.OfType<BuildingBlockRequirementAttribute>()
                        .Select(link => link.RequirementId).Distinct().Order(StringComparer.Ordinal),
                    Callers = calls[operation.OperationId].OrderBy(d => d.SourceAssemblyName, StringComparer.Ordinal)
                        .ThenBy(d => d.SourceTypeName, StringComparer.Ordinal)
                        .Select(d => new { d.SourceAssemblyName, d.SourceTypeName })
                };
            });
        return JsonSerializer.Serialize(new { SchemaVersion = 2, DependencyCoverage = "StaticContractCalls", Operations = operations }, Format)
            .Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static string? Symbol(MethodInfo? method) =>
        method is null ? null : $"{method.DeclaringType!.FullName}.{method.Name}";

    private static string TypeName(Type type)
    {
        if (type.IsArray) return TypeName(type.GetElementType()!) + "[]";
        if (!type.IsGenericType) return type.FullName ?? type.Name;
        var name = type.GetGenericTypeDefinition().FullName!;
        return name[..name.IndexOf('`')] + "<" + string.Join(",", type.GenericTypeArguments.Select(TypeName)) + ">";
    }
}
