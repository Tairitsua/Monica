using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Monica.Generators.Operations.Symbols;

namespace Monica.Generators.Operations;

/// <summary>Compiles each declaration once into role-owned bindings, contract clients and host inventory.</summary>
[Generator]
public sealed class OperationSourceGenerator : IIncrementalGenerator
{
    private const string EXPORT = "Monica.ApplicationModel.Export.v4";
    private const string CATALOG = "Monica.ApplicationModel.Catalog.v4";
    private const string MODULE_ATTRIBUTE = "Monica.ApplicationModel.Models.GeneratedOperationModuleAttribute";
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
                if (input.Left.Right) EmitCatalog(ctx, input.Left.Left, input.Right);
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
                var intent = contract.Argument(1);
                if (caller is null || domain is null || intent is not ("Query" or "Command")) continue;
                dependencies.Add($"new({Literal(own.Name)}, {Literal(caller.ToDisplayString())}, {Literal(Id(method, domain, intent))})");
            }
        }
        var ordered = operations.OrderBy(o => o.Id, StringComparer.Ordinal).ToArray();
        CheckDuplicates(ctx, ordered);
        string? module = null;
        if (ordered.Length > 0 || dependencies.Count > 0)
        {
            module = "Operations_" + string.Concat(own.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            ctx.AddSource("ApplicationOperations.g.cs", OperationEmitter.Module(module, ordered, dependencies.ToArray()));
        }
        if (owner != null || ordered.Length > 0)
        {
            owner ??= new XElement("Assembly", new XAttribute("Name", own.Name));
            OperationInventory.Export(owner, ordered);
            ctx.AddSource("ApplicationRoleMetadata.g.cs", Metadata(EXPORT, owner));
        }
        if (isHost) EmitHost(ctx, compilation, owner, module);
    }

    private static void CheckDuplicates(SourceProductionContext ctx, OperationModel[] operations)
    {
        foreach (var group in operations.GroupBy(o => o.Id, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            if (group.Count(o => o.Implementation is null) > 1 || group.Count(o => o.Implementation != null) > 1 ||
                group.Any(o => !SymbolEqualityComparer.Default.Equals(first.Method, o.Method)))
                Error(ctx, first.Implementation ?? first.Method, $"Duplicate operation ID '{group.Key}'.");
        }
        foreach (var api in operations.Where(o => o.Implementation == null).GroupBy(o => (o.Domain, o.Intent)))
        {
            var type = api.First().Method.ContainingType;
            if (api.Any(o => !SymbolEqualityComparer.Default.Equals(type, o.Method.ContainingType)))
                Error(ctx, type, $"Declare only one {api.Key.Intent} API for domain '{api.Key.Domain}'.");
        }
        foreach (var route in operations.Where(o => o.PublicHttp != null)
                     .GroupBy(o => OperationTransport.RouteKey(o.PublicHttp!.Verb, o.PublicHttp.Path), StringComparer.OrdinalIgnoreCase))
            if (route.Count() > 1)
                Error(ctx, route.First().Implementation!, $"Duplicate public HTTP route '{route.Key}'.");
    }

    private static void ReadType(SourceProductionContext ctx, XElement? owner, INamedTypeSymbol type, List<OperationModel> operations)
    {
        var methods = Methods(type).ToArray();
        if (type.Attr("ApplicationContract") is { } contract)
        {
            if (type.TypeKind != TypeKind.Interface || type.IsGenericType || type.DeclaredAccessibility != Accessibility.Public ||
                type.ContainingType != null || type.Interfaces.Length != 0 || methods.Length == 0 ||
                type.GetMembers().Any(m => m is IPropertySymbol or IEventSymbol or IFieldSymbol))
            {
                Error(ctx, type, "An application contract must be a top-level public non-generic interface with operation methods only.");
                return;
            }
            var domain = contract.Argument(0);
            var intent = contract.Argument(1);
            if (string.IsNullOrWhiteSpace(domain) || domain != domain!.Trim() || intent is not ("Command" or "Query"))
            {
                Error(ctx, type, "An application contract requires a domain and Command or Query intent.");
                return;
            }
            var valid = ValidateContractPolicy(ctx, type);
            foreach (var method in methods) valid &= ValidateContractPolicy(ctx, method);
            if (!valid) return;
            foreach (var method in methods) Add(method, null, domain, "", intent);
            return;
        }

        var marker = type.ApplicationServiceBase();
        if (type.TypeKind == TypeKind.Class && type.AllInterfaces.Any(i => i.Attr("ApplicationContract") != null))
        {
            Error(ctx, type, "Bind one API method with CommandHandler<TApi> or QueryHandler<TApi>. Only the generated client implements the API.");
            return;
        }
        foreach (var method in methods)
            if (method.HasAnnotations() && (marker == null || type.IsAbstract || !IsEntry(method)))
                Error(ctx, method, "Operation annotations require a public instance method on a concrete handler or resource.");

        if (marker == null || type.IsAbstract) return;
        if (marker.Name == "ApplicationService" || type.IsGenericType || type.IsFileLocal ||
            owner?.Attribute("Role")?.Value is not { } role)
        {
            Error(ctx, type, "Use a closed CommandHandler, QueryHandler or ResourceService in an assembly with ApplicationRole.");
            return;
        }
        var roleDomain = owner.Attribute("Domain")!.Value;
        var entries = methods.Where(IsEntry).ToArray();
        if (marker.Name == "ResourceService")
        {
            if (entries.Length == 0) Error(ctx, type, "A resource requires at least one public HTTP operation.");
            foreach (var entry in entries)
            {
                var command = entry.Attr("CommandOperation") != null;
                if (command == (entry.Attr("QueryOperation") != null) || entry.Attr("Operation") != null)
                    Error(ctx, entry, "Each resource method requires exactly one CommandOperation or QueryOperation.");
                else
                    Add(entry, entry, roleDomain, role, command ? "Command" : "Query", resource: true);
            }
            return;
        }
        if (entries.Length != 1)
        {
            Error(ctx, type, "A handler must declare exactly one public instance method. Make helpers private or internal.");
            return;
        }
        var target = entries[0];
        var handlerIntent = marker.Name == "CommandHandler" ? "Command" : "Query";
        if (target.Attr("CommandOperation") != null || target.Attr("QueryOperation") != null)
        {
            Error(ctx, target, "The handler base supplies intent. Only resource methods declare CommandOperation or QueryOperation.");
            return;
        }
        if (marker.Arity == 0)
        {
            Add(target, target, roleDomain, role, handlerIntent);
            return;
        }
        if (marker.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Interface } api ||
            api.Attr("ApplicationContract") is not { } declaration || declaration.Argument(0) != roleDomain ||
            declaration.Argument(1) != handlerIntent)
        {
            Error(ctx, type, $"Bind a {handlerIntent} API in the handler's domain '{roleDomain}'.");
            return;
        }
        var matches = Methods(api).Where(m => m.Name == target.Name).ToArray();
        if (matches.Length != 1 || !Matches(matches[0], target))
        {
            Error(ctx, target, $"Match one method of '{api}' by name, parameter names, order, types, nullability and return type.");
            return;
        }
        // A referenced API may have been built without the generator.
        if (api.DeclaringSyntaxReferences.IsEmpty &&
            (!ValidateContractPolicy(ctx, api, target) || !ValidateContractPolicy(ctx, matches[0], target))) return;
        Add(matches[0], target, roleDomain, role, handlerIntent);

        static bool IsEntry(IMethodSymbol method) => method.DeclaredAccessibility == Accessibility.Public && !method.IsStatic;

        void Add(IMethodSymbol declared, IMethodSymbol? implementation, string domain, string roleId, string intent,
            bool resource = false)
        {
            try { operations.Add(new OperationModel(declared, implementation, domain, roleId, intent, resource)); }
            catch (InvalidOperationException e) { Error(ctx, implementation ?? declared, e.Message); }
        }
    }

    private static bool ValidateContractPolicy(SourceProductionContext ctx, ISymbol declaration, IMethodSymbol? target = null)
    {
        foreach (var attribute in declaration.GetAttributes())
        {
            if (attribute.AttributeClass is not { } type) continue;
            if (type.ToDisplayString() != "Monica.Core.Execution.ExecutionTransactionAttribute" &&
                !type.AllInterfaces.Any(i => i.ToDisplayString() is
                    "Microsoft.AspNetCore.Authorization.IAuthorizeData" or
                    "Microsoft.AspNetCore.Authorization.IAllowAnonymous" or
                    "Microsoft.AspNetCore.Authorization.IAuthorizationRequirementData")) continue;

            Error(ctx, target ?? declaration,
                $"Move '{type.Name}' from '{declaration}' to its handler. The implementation owns authorization and transactions.");
            return false;
        }
        return true;
    }

    private static bool Matches(IMethodSymbol api, IMethodSymbol handler)
    {
        var comparer = SymbolEqualityComparer.IncludeNullability;
        if (api.Parameters.Length != handler.Parameters.Length || !comparer.Equals(api.ReturnType, handler.ReturnType)) return false;
        for (var i = 0; i < api.Parameters.Length; i++)
        {
            var expected = api.Parameters[i];
            var actual = handler.Parameters[i];
            if (expected.Name != actual.Name || !comparer.Equals(expected.Type, actual.Type)) return false;
        }
        return true;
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

    private static void EmitCatalog(SourceProductionContext ctx, Compilation compilation, ImmutableArray<string> inputs)
    {
        if (inputs.IsEmpty) throw new InvalidOperationException("Application catalog needs producer project references and Monica.ApplicationCatalog.targets.");
        var assemblies = inputs.Select(s => XElement.Parse(s))
            .Concat(compilation.SourceModule.ReferencedAssemblySymbols.Select(a => Payload(a, EXPORT))
                .OfType<string>().Select(s => XElement.Parse(s)))
            .OrderBy(e => (string?)e.Attribute("Name"), StringComparer.Ordinal).ToArray();
        OperationInventory.Validate(assemblies);
        ctx.AddSource("GeneratedApplicationCatalog.g.cs", Metadata(CATALOG, new XElement("Catalog", assemblies)));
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
            if (Payload(assembly, CATALOG) is { } payload)
            {
                if (catalog != null) throw new InvalidOperationException("Only one product application catalog can be referenced.");
                catalog = XElement.Parse(payload);
            }
            if (Payload(assembly, EXPORT) is { } data) local.Add(XElement.Parse(data));
            else if (ReadOwner(assembly) is { } declaration) local.Add(declaration);
            var marker = assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MODULE_ATTRIBUTE);
            if (marker?.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol t) modules.Add(t.TypeName());
        }
        var all = (catalog?.Elements("Assembly") ?? local).OrderBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal).ToArray();
        OperationInventory.Validate(all);
        if (catalog != null && (local.Any(e => !all.Any(a => XElement.DeepEquals(e, a))) ||
            all.Any(a => a.Elements("Contract").Any() && !local.Any(e => XElement.DeepEquals(e, a)))))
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
        code.AppendLine("], new Dictionary<string, string>(global::System.StringComparer.Ordinal) {");
        foreach (var operation in all.SelectMany(a => a.Elements("Operation"))
                     .OrderBy(o => o.Attribute("Id")!.Value, StringComparer.Ordinal))
            code.AppendLine($"{{ {Value(operation, "Id")}, {Value(operation.Parent!, "Role")} }},");
        code.AppendLine("});");
        code.AppendLine("/// <inheritdoc/>\npublic IReadOnlyList<string> LocalAssemblies { get; } = [");
        foreach (var item in local.Where(e => e.Attribute("Domain") != null).OrderBy(e => e.Attribute("Name")!.Value, StringComparer.Ordinal))
            code.AppendLine(Literal(item.Attribute("Name")!.Value) + ",");
        code.AppendLine("];\n/// <inheritdoc/>\npublic IReadOnlyList<ApplicationDomainDefinition> Domains { get; } = [");
        foreach (var item in all.Where(e => e.Attribute("Role") == null && e.Attribute("Domain") != null))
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
