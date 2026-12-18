using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace Monica.Generators.Operations;

/// <summary>Joins Protocol declarations to role exports without loading implementation assemblies.</summary>
internal static class OperationInventory
{
    private static readonly SymbolDisplayFormat Signature = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName)
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
                                  SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    internal static void Export(XElement assembly, IEnumerable<OperationModel> operations)
    {
        foreach (var operation in operations)
        {
            var method = operation.Method;
            var contract = operation.Contract
                ? new XElement("Contract",
                    new XAttribute("Id", operation.Id),
                    new XAttribute("Domain", operation.Domain),
                    new XAttribute("Intent", operation.Intent),
                    new XAttribute("Api", $"{method.ContainingAssembly.Name}:{method.ContainingType}"),
                    new XAttribute("Signature", method.ToDisplayString(Signature)),
                    new XAttribute("Active", operation.Active),
                    new XAttribute("Rpc", operation.InternalRpc))
                : null;
            if (operation.Implementation == null)
            {
                assembly.Add(contract);
                continue;
            }
            var entry = new XElement("Operation", new XAttribute("Id", operation.Id),
                new XAttribute("Type", operation.Implementation.ContainingType.ToDisplayString()),
                new XAttribute("Method", operation.Implementation.Name), contract);
            if (operation.PublicHttp is { } http)
            {
                entry.SetAttributeValue("Verb", http.Verb);
                entry.SetAttributeValue("Route", http.Path);
            }
            assembly.Add(entry);
        }
    }

    internal static void Validate(XElement[] assemblies)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apis = new Dictionary<(string Domain, string Intent), string>();
        var contracts = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        var implementations = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        var routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            var domain = (string?)assembly.Attribute("Domain");
            var name = Required(assembly, "Name");
            if (assembly.Name != "Assembly" || !names.Add(name))
                throw new InvalidOperationException($"Invalid or duplicate application assembly '{name}'.");
            if (assembly.Attribute("Role") is { } role)
            {
                if (!roles.Add(role.Value)) throw new InvalidOperationException($"Duplicate role '{role.Value}'.");
            }
            else if (domain != null)
            {
                if (!domains.Add(domain)) throw new InvalidOperationException($"Duplicate domain '{domain}'.");
            }
            else if (!assembly.Elements("Contract").Any())
                throw new InvalidOperationException($"Missing domain or contract on application assembly '{name}'.");

            foreach (var declaration in assembly.Elements("Contract"))
            {
                var key = (Domain: Required(declaration, "Domain"), Intent: Required(declaration, "Intent"));
                var api = Required(declaration, "Api");
                if (apis.TryGetValue(key, out var other) && api != other)
                    throw new InvalidOperationException($"Multiple {key.Intent} APIs declared for domain '{key.Domain}'.");
                apis[key] = api;
                var id = Required(declaration, "Id");
                if (contracts.ContainsKey(id)) throw new InvalidOperationException($"Duplicate contract operation ID '{id}'.");
                contracts.Add(id, declaration);
            }
            foreach (var operation in assembly.Elements("Operation"))
            {
                var id = Required(operation, "Id");
                if (assembly.Attribute("Role") == null) throw new InvalidOperationException($"Missing role for operation '{id}'.");
                if (implementations.ContainsKey(id)) throw new InvalidOperationException($"Multiple implementations of '{id}'.");
                implementations.Add(id, operation);
                if (operation.Attribute("Route") is not { } path) continue;
                var verb = Required(operation, "Verb");
                if (!routes.Add(OperationTransport.RouteKey(verb, path.Value)))
                    throw new InvalidOperationException($"Duplicate public HTTP route '{verb} {path.Value}'.");
            }
        }
        foreach (var role in assemblies.Where(e => e.Attribute("Role") != null))
            if (!domains.Contains(Required(role, "Domain")))
                throw new InvalidOperationException($"Undefined domain '{role.Attribute("Domain")!.Value}'.");
        foreach (var id in contracts.Keys)
            if (!implementations.ContainsKey(id))
                throw new InvalidOperationException($"Missing implementation of '{id}'. Include the owning role or the full product catalog.");
        foreach (var item in implementations)
        {
            var operation = item.Value;
            contracts.TryGetValue(item.Key, out var declaration);
            if (!XNode.DeepEquals(declaration, operation.Element("Contract")) ||
                declaration != null && Required(declaration, "Domain") != Required(operation.Parent!, "Domain"))
                throw new InvalidOperationException($"Operation '{item.Key}' does not match its API. Reference and rebuild the declaring Protocol.");
        }
    }

    private static string Required(XElement element, string key) =>
        element.Attribute(key)?.Value is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Missing {key} on application catalog element '{element.Name}'.");
}
