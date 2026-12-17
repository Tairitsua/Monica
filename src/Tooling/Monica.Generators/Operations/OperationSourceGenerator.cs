using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Monica.Generators.Operations.Symbols;

namespace Monica.Generators.Operations;

/// <summary>Compiles each declaration once into role-owned bindings, contract clients and host inventory.</summary>
[Generator]
public sealed class OperationSourceGenerator : IIncrementalGenerator
{
    private const string Export = "Monica.ApplicationModel.Export.v3";
    private const string Catalog = "Monica.ApplicationModel.Catalog.v3";
    private const string ModuleAttribute = "Monica.ApplicationModel.Models.GeneratedOperationModuleAttribute";
    private static readonly DiagnosticDescriptor InvalidMethod = new("MO1001", "Invalid operation declaration", "{0}",
        "Operations", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidOwnership = new("MO1002", "Invalid ownership or operation catalog", "{0}",
        "Operations", DiagnosticSeverity.Error, true);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var catalog = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.MonicaApplicationCatalog", out var value) &&
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
        var inputs = context.AdditionalTextsProvider.Where(static f =>
            f.Path.EndsWith(".monica-application.xml", StringComparison.OrdinalIgnoreCase))
            .Select(static (f, token) => f.GetText(token)?.ToString() ?? "").Collect();
        context.RegisterSourceOutput(context.CompilationProvider.Combine(catalog).Combine(inputs), static (ctx, input) =>
        {
            try
            {
                if (input.Left.Right) EmitCatalog(ctx, input.Right);
                else Generate(ctx, input.Left.Left);
            }
            catch (Exception e) when (e is InvalidOperationException or System.Xml.XmlException or ArgumentException)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(InvalidOwnership, Location.None, e.Message));
            }
        });
    }

    private static void Generate(SourceProductionContext ctx, Compilation compilation)
    {
        if (compilation.GetTypeByMetadataName(Annotations + "ApplicationContractAttribute") is null) return;
        var own = compilation.Assembly;
        var owner = ReadOwner(own);
        var operations = new List<OperationModel>();
        var declarations = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var dependencies = new SortedSet<string>(StringComparer.Ordinal);
        var token = ctx.CancellationToken;
        var isHost = own.Attr("ApplicationHost") is not null;
        foreach (var tree in compilation.SyntaxTrees)
        {
            token.ThrowIfCancellationRequested();
            var root = tree.GetRoot(token);
            var semantic = compilation.GetSemanticModel(tree);
            foreach (var node in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (node.AttributeLists.Count == 0 && node.BaseList == null && !node.Members.OfType<MethodDeclarationSyntax>().Any(m => m.AttributeLists.Count > 0))
                    continue;
                if (semantic.GetDeclaredSymbol(node, token) is not INamedTypeSymbol type || !declarations.Add(type)) continue;
                ReadType(ctx, owner, type, operations);
            }
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax and not MemberBindingExpressionSyntax) continue;
                if (semantic.GetSymbolInfo(call, token).Symbol is not IMethodSymbol method ||
                    method.ContainingType.TypeKind != TypeKind.Interface ||
                    method.ContainingType.Attr("ApplicationContract") is not { } contract) continue;
                var caller = semantic.GetEnclosingSymbol(call.SpanStart, token)?.ContainingType;
                var domain = contract.Argument(0);
                if (caller is null || domain is null || !method.IsOperation()) continue;
                dependencies.Add($"new({Literal(own.Name)}, {Literal(caller.ToDisplayString())}, {Literal(Id(method, domain))})");
            }
        }
        var duplicates = operations.GroupBy(o => o.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count(o => o.Implementation is null) > 1 || g.Count(o => o.Implementation != null) > 1);
        foreach (var duplicate in duplicates)
            Error(ctx, duplicate.First().Method, $"Duplicate operation ID '{duplicate.Key}'.");
        string? module = null;
        if (operations.Count > 0 || dependencies.Count > 0)
        {
            module = "Operations_" + string.Concat(own.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            ctx.AddSource("ApplicationOperations.g.cs", OperationEmitter.Module(module,
                operations.OrderBy(o => o.Id, StringComparer.Ordinal).ToArray(), dependencies.ToArray()));
        }
        if (owner != null)
        {
            foreach (var operation in operations.Where(o => o.Implementation != null))
                owner.Add(new XElement("Operation", new XAttribute("Id", operation.Id),
                    new XAttribute("Type", operation.Implementation!.ContainingType.ToDisplayString()),
                    new XAttribute("Method", operation.Method.Name)));
            ctx.AddSource("ApplicationRoleMetadata.g.cs", Metadata(Export, owner));
        }
        if (isHost) EmitHost(ctx, compilation, owner, module);
    }

    private static void ReadType(SourceProductionContext ctx, XElement? owner, INamedTypeSymbol type, List<OperationModel> operations)
    {
        var contract = type.Attr("ApplicationContract");
        if (contract != null)
        {
            if (type.TypeKind != TypeKind.Interface || type.IsGenericType || type.DeclaredAccessibility != Accessibility.Public ||
                type.ContainingType != null || type.Interfaces.Length != 0 || type.GetMembers().Any(m => m is IPropertySymbol or IEventSymbol))
            {
                Error(ctx, type, "An application contract must be a top-level public non-generic interface with operation methods only.");
                return;
            }
            foreach (var method in Methods(type)) Add(method, null, contract.Argument(0), contract.Argument(1));
            return;
        }
        if (type.TypeKind != TypeKind.Class || type.IsAbstract) return;
        var group = type.Attr("OperationGroup");
        var implemented = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var iface in type.AllInterfaces)
        {
            if (iface.Attr("ApplicationContract") is not { } declaration) continue;
            if (owner?.Attribute("Role")?.Value != declaration.Argument(1) || owner?.Attribute("Domain")?.Value != declaration.Argument(0))
            {
                Error(ctx, type, $"Implementation of '{iface}' belongs to a different application role.");
                continue;
            }
            foreach (var m in Methods(iface))
            {
                if (type.FindImplementationForInterfaceMember(m) is not IMethodSymbol implementation ||
                    implementation.DeclaredAccessibility != Accessibility.Public || implementation.IsOperation() ||
                    implementation.Attr("PublicHttp") != null || implementation.Attr("LocalOnly") != null ||
                    implementation.Attr("InternalOperation") != null || !implemented.Add(implementation))
                {
                    Error(ctx, type, $"Implement '{m.Name}' exactly once. Declare intent and exposure on its contract only.");
                    continue;
                }
                Add(m, implementation, declaration.Argument(0), declaration.Argument(1));
            }
        }
        foreach (var method in Methods(type))
        {
            if (implemented.Contains(method) || !method.IsOperation() && method.Attr("PublicHttp") == null &&
                method.Attr("LocalOnly") == null && method.Attr("InternalOperation") == null) continue;
            if (group is null)
            {
                Error(ctx, method, "An HTTP-only method requires an OperationGroup.");
                continue;
            }
            Add(method, method, owner?.Attribute("Domain")?.Value, owner?.Attribute("Role")?.Value);
        }

        void Add(IMethodSymbol m, IMethodSymbol? target, string? domain, string? role)
        {
            if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(role) || target?.ContainingType.IsGenericType == true)
            {
                Error(ctx, type, "An operation needs a named domain, one role and a closed implementation.");
                return;
            }
            try { operations.Add(new OperationModel(m, target, domain!, role!)); }
            catch (InvalidOperationException e) { Error(ctx, target ?? m, e.Message); }
        }
    }

    private static void Error(SourceProductionContext ctx, ISymbol symbol, string message) =>
        ctx.ReportDiagnostic(Diagnostic.Create(InvalidMethod, symbol.Locations.FirstOrDefault(l => l.IsInSource), message));

    private static XElement? ReadOwner(IAssemblySymbol assembly)
    {
        var domain = assembly.Attr("ApplicationDomain");
        var role = assembly.Attr("ApplicationRole");
        if (domain is null && role is null) return null;
        if (domain != null && role != null) throw new InvalidOperationException($"Assembly '{assembly.Name}' cannot declare both a role and a domain.");
        var id = domain?.Argument(0) ?? role.Argument(1);
        if (string.IsNullOrWhiteSpace(id) || id != id!.Trim())
            throw new InvalidOperationException($"Assembly '{assembly.Name}' has an invalid domain identifier.");
        var entry = new XElement("Assembly", new XAttribute("Name", assembly.Name), new XAttribute("Domain", id));
        if (role != null)
        {
            var key = role.Argument(0);
            if (string.IsNullOrWhiteSpace(key) || key != key!.Trim() || role.Named("Criticality") is int value && value is not (0 or 1))
                throw new InvalidOperationException($"Assembly '{assembly.Name}' has an invalid role declaration.");
            entry.SetAttributeValue("Role", key);
            entry.SetAttributeValue("Workload", role.Named("WorkloadOwner"));
            if (role.Named("Criticality") is 1) entry.SetAttributeValue("Optional", "true");
        }
        else entry.SetAttributeValue("Background", domain.Named("BackgroundRole"));
        return entry;
    }

    private static string Metadata(string key, XElement payload) =>
        $"// <auto-generated/>\n[assembly: global::System.Reflection.AssemblyMetadata({Literal(key)}, {Literal(payload.ToString(SaveOptions.DisableFormatting))})]\n";

    private static void Validate(IEnumerable<XElement> entries)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var implementations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            var domain = (string?)e.Attribute("Domain");
            var name = (string?)e.Attribute("Name");
            if (e.Name != "Assembly" || string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(name) || !names.Add(name!))
                throw new InvalidOperationException($"Invalid or duplicate application assembly '{name}'.");
            if (e.Attribute("Role") is { } role)
            {
                if (!roles.Add(role.Value)) throw new InvalidOperationException($"Duplicate role '{role.Value}'.");
            }
            else if (!domains.Add(domain!)) throw new InvalidOperationException($"Duplicate domain '{domain}'.");
            foreach (var op in e.Elements("Operation"))
                if (!implementations.Add(op.Attribute("Id")!.Value)) throw new InvalidOperationException($"Multiple implementations of '{op.Attribute("Id")!.Value}'.");
        }
        foreach (var role in entries.Where(e => e.Attribute("Role") != null))
            if (!domains.Contains(role.Attribute("Domain")!.Value)) throw new InvalidOperationException($"Undefined domain '{role.Attribute("Domain")!.Value}'.");
    }

    private static void EmitCatalog(SourceProductionContext ctx, ImmutableArray<string> inputs)
    {
        if (inputs.IsEmpty) throw new InvalidOperationException("Application catalog needs producer project references and Monica.ApplicationCatalog.targets.");
        var assemblies = inputs.Select(s => XElement.Parse(s)).OrderBy(e => (string?)e.Attribute("Name"), StringComparer.Ordinal).ToArray();
        Validate(assemblies);
        ctx.AddSource("GeneratedApplicationCatalog.g.cs", Metadata(Catalog, new XElement("Catalog", assemblies)));
    }

    private static string? Payload(IAssemblySymbol assembly, string name) =>
        assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyMetadataAttribute"
            && a.Argument(0) == name).Argument(1);

    private static void EmitHost(SourceProductionContext ctx, Compilation compilation, XElement? owner, string? module)
    {
        var local = new List<XElement>();
        var modules = new SortedSet<string>(StringComparer.Ordinal);
        XElement? catalog = null;
        if (owner != null) local.Add(owner);
        if (module != null) modules.Add("global::Monica.Generated." + module);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (Payload(assembly, Catalog) is { } payload)
            {
                if (catalog != null) throw new InvalidOperationException("Only one product application catalog can be referenced.");
                catalog = XElement.Parse(payload);
            }
            if (Payload(assembly, Export) is { } data) local.Add(XElement.Parse(data));
            else if (ReadOwner(assembly) is { } declaration) local.Add(declaration);
            var marker = assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ModuleAttribute);
            if (marker?.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol t) modules.Add(t.TypeName());
        }
        var all = (catalog?.Elements("Assembly") ?? local).OrderBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal).ToArray();
        Validate(all);
        if (catalog != null && local.Any(e => !all.Any(a => XElement.DeepEquals(e, a))))
            throw new InvalidOperationException("The product catalog is stale or missing a locally referenced assembly.");
        var code = new StringBuilder("""
            // <auto-generated/>
            #nullable enable
            using global::System.Collections.Generic;
            using global::Monica.ApplicationModel.Models;
            [assembly: global::Monica.ApplicationModel.Annotations.GeneratedApplicationManifest(typeof(global::Monica.Generated.GeneratedApplicationManifest))]
            namespace Monica.Generated;
            /// <summary>Application ownership and operation bindings for this executable.</summary>
            public sealed class GeneratedApplicationManifest : global::Monica.ApplicationModel.Abstractions.IApplicationManifest
            {

            """);
        code.AppendLine("private readonly OperationCatalog _catalog = new([");
        foreach (var type in modules) code.AppendLine($"new {type}(),");
        code.AppendLine("]);");
        code.AppendLine("/// <inheritdoc/>\npublic IReadOnlyList<string> LocalAssemblies { get; } = [");
        foreach (var item in local.OrderBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal))
            code.AppendLine(Literal(item.Attribute("Name")!.Value) + ",");
        code.AppendLine("];\n/// <inheritdoc/>\npublic IReadOnlyList<ApplicationDomainDefinition> Domains { get; } = [");
        foreach (var item in all.Where(e => e.Attribute("Role") == null))
            code.AppendLine($"new({Value(item, "Domain")}, {Value(item, "Name")}, {Value(item, "Background")}),");
        code.AppendLine("];\n/// <inheritdoc/>\npublic IReadOnlyList<ApplicationRoleDefinition> Roles { get; } = [");
        foreach (var item in all.Where(e => e.Attribute("Role") != null))
        {
            var criticality = item.Attribute("Optional") == null ? "" : " { Criticality = global::Monica.Core.ApplicationRoles.RoleCriticality.Optional }";
            code.AppendLine($"new({Value(item, "Role")}, {Value(item, "Domain")}, {Value(item, "Name")}, {Value(item, "Workload")}){criticality},");
        }
        code.AppendLine("""
            ];
            /// <inheritdoc/>
            public IReadOnlyList<ApplicationOperationDefinition> Operations => _catalog.Operations;
            /// <inheritdoc/>
            public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => _catalog.ApiClients;
            /// <inheritdoc/>
            public IReadOnlyList<ApplicationDependencyDefinition> Dependencies => _catalog.Dependencies;
            }
            """);
        ctx.AddSource("GeneratedApplicationManifest.g.cs", code.ToString());

        static string Value(XElement e, string key) => e.Attribute(key) is { } a ? Literal(a.Value) : "null";
    }
}
