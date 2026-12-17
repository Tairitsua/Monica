using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Monica.Generators.Operations;

internal static class Symbols
{
    internal const string Annotations = "Monica.ApplicationModel.Annotations.";
    internal static AttributeData? Attr(this ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Annotations + name + "Attribute");

    internal static object? Named(this AttributeData? a, string name) =>
        a?.NamedArguments.FirstOrDefault(k => k.Key == name).Value.Value;

    internal static string? Argument(this AttributeData? a, int index)
    {
        if (a is null || a.ConstructorArguments.Length <= index) return null;
        var value = a.ConstructorArguments[index];
        if (value.Kind == TypedConstantKind.Enum && value.Type is INamedTypeSymbol type)
            return type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f =>
                f.HasConstantValue && Equals(f.ConstantValue, value.Value))?.Name;
        return value.Value as string;
    }

    internal static string TypeName(this ISymbol s) => s.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    internal static string Literal(string s) => SymbolDisplay.FormatLiteral(s, true);
    internal static bool IsCancellation(this IParameterSymbol p) => p.Type.ToDisplayString() == "System.Threading.CancellationToken";
    internal static bool IsScalar(this ITypeSymbol t)
    {
        if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            t = nullable.TypeArguments[0];
        return t.TypeKind == TypeKind.Enum || t.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_String
            || t.ToDisplayString() is "System.Guid" or "System.DateTime" or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly";
    }

    internal static bool IsOperation(this IMethodSymbol method) =>
        method.Attr("CommandOperation") is not null || method.Attr("QueryOperation") is not null;

    internal static string Id(IMethodSymbol method, string domain) =>
        ((method.Attr("CommandOperation") ?? method.Attr("QueryOperation")).Named("Id") as string)
        ?? $"{domain}.{method.ContainingType.Name}.{method.Name}";

    internal static IEnumerable<IMethodSymbol> Methods(INamedTypeSymbol t) =>
        t.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsImplicitlyDeclared);
}

/// <summary>One method declaration, optionally paired with a local implementation in this compilation.</summary>
internal sealed class OperationModel
{
    internal string Id { get; }
    internal string Domain { get; }
    internal string Role { get; }
    internal IMethodSymbol Method { get; }
    internal IMethodSymbol? Implementation { get; }
    internal ITypeSymbol Result { get; }
    internal string Intent { get; }
    internal string Exposure { get; }
    internal bool Active { get; }
    internal bool Stream { get; }
    internal bool Contract => Method.ContainingType.TypeKind == TypeKind.Interface;
    internal ImmutableArray<(string Verb, string Path, string Binding, bool Canonical)> Routes { get; }
    internal ImmutableArray<IParameterSymbol> Inputs { get; }

    internal OperationModel(IMethodSymbol method, IMethodSymbol? implementation, string domain, string role)
    {
        Method = method;
        Implementation = implementation;
        Domain = domain;
        Role = role;
        var command = method.Attr("CommandOperation");
        var query = method.Attr("QueryOperation");
        if ((command is null) == (query is null)) throw Invalid("Declare exactly one CommandOperation or QueryOperation.");
        Intent = command is null ? "Query" : "Command";
        Id = Symbols.Id(method, domain);
        if (!Regex.IsMatch(Id, @"^[\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*$"))
            throw Invalid("The operation ID must contain non-empty path-safe segments.");
        var owner = method.ContainingType;
        Active = !Contract || owner.Attr("ApplicationContract").Named("Placement") is 1 ||
                 (command ?? query).Named("Placement") is 1;
        if (method.DeclaredAccessibility != Accessibility.Public || method.IsStatic || method.IsGenericMethod ||
            method.ReturnsByRef || method.ReturnsByRefReadonly || method.Parameters.Any(p => p.IsParams || p.RefKind != RefKind.None) ||
            method.Parameters.Take(Math.Max(0, method.Parameters.Length - 1)).Any(p => p.IsCancellation()) ||
            Symbols.Methods(owner).Count(m => m.Name == method.Name) != 1)
            throw Invalid("Use one public instance method without overloads, generics, ref, out, params or non-final cancellation.");
        Inputs = method.Parameters.Where(p => !p.IsCancellation()).ToImmutableArray();
        if (Inputs.Count(p => !p.Type.IsScalar()) > 1)
            throw Invalid("Declare at most one input object alongside scalar keys.");
        if (method.ReturnType is not INamedTypeSymbol { TypeArguments.Length: 1 } ret)
            throw Invalid("Return Task<Result>, Task<Result<T>> or an HTTP-only response.");
        Stream = ret.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IAsyncEnumerable<T>";
        if (!Stream && !(ret.Name == "Task" && ret.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"))
            throw Invalid("The method must be asynchronous.");
        Result = Stream ? ret : ret.TypeArguments[0];
        if (ret.NullableAnnotation == NullableAnnotation.Annotated || !Stream && Result.NullableAnnotation == NullableAnnotation.Annotated)
            throw Invalid("The response must be non-null. Declare optional data inside Result<T>.");
        var envelope = Result.Name == "Result" && Result.ContainingNamespace.ToDisplayString() == "Monica.Core.Results";
        if (Contract && (Stream || !envelope || Inputs.Any(p => Forbidden(p.Type) ||
            p.Type.TypeKind == TypeKind.Interface && p.Type.ContainingNamespace.ToDisplayString() != "System.Collections.Generic") || Forbidden(Result)))
            throw Invalid("Contract methods require transport-independent input and Task<Result> or Task<Result<T>>.");
        if (!Contract && !Stream && !envelope && !IsHttpResponse(Result) && !Result.AllInterfaces.Any(IsHttpResponse))
            throw Invalid("HTTP operations require a result envelope, an HTTP result or an asynchronous stream.");
        var http = method.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == Symbols.Annotations + "PublicHttpAttribute").ToArray();
        var local = method.Attr("LocalOnly") is not null;
        var reserved = method.Attr("InternalOperation") is not null;
        if ((http.Length > 0 ? 1 : 0) + (local ? 1 : 0) + (reserved ? 1 : 0) != 1 || !Contract && http.Length == 0)
            throw Invalid("Choose one exposure. Group methods require PublicHttp.");
        Exposure = local ? "LocalOnly" : reserved ? "Internal" : "PublicHttp";
        var routes = ImmutableArray.CreateBuilder<(string, string, string, bool)>();
        if (reserved)
        {
            var path = "_monica/internal/v1/" + Id;
            routes.Add(("POST", path, "Body", true));
        }
        var prefix = Contract ? "" : owner.Attr("OperationGroup").Argument(0) ?? "";
        foreach (var attribute in http)
        {
            var path = (prefix.Trim('/') + "/" + (attribute.Argument(1) ?? "").Trim('/')).Trim('/');
            if (path.StartsWith("_monica/", StringComparison.OrdinalIgnoreCase) || path.Contains("..") || path.Contains("://"))
                throw Invalid("Public paths cannot use reserved or absolute addresses.");
            var verb = attribute.Argument(0)?.ToUpperInvariant() ?? throw Invalid("Unknown HTTP verb.");
            var binding = attribute.Named("Binding") switch
            {
                1 => "Query", 2 => "Body", 3 => "Form",
                _ => verb is "GET" or "DELETE" ? "Query" : "Body"
            };
            if (Contract && binding == "Form") throw Invalid("Form data is HTTP-only.");
            CheckKeys(path);
            routes.Add((verb, path, binding, http.Length == 1 || attribute.Named("Canonical") is true));
        }
        Routes = routes.ToImmutable();
        if (Contract && !local && Routes.Count(r => r.Canonical) != 1)
            throw Invalid("Choose one canonical outgoing HTTP binding.");
    }

    private void CheckKeys(string path)
    {
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dto = Inputs.FirstOrDefault(p => !p.Type.IsScalar());
        for (var t = dto?.Type as INamedTypeSymbol; t != null; t = t.BaseType)
        foreach (var field in t.GetMembers().OfType<IPropertySymbol>())
        {
            fields.Add(field.Name);
            foreach (var annotation in field.GetAttributes().Where(a => a.AttributeClass?.Name == "JsonPropertyNameAttribute"))
                if (annotation.Argument(0) is { } name) fields.Add(name);
        }
        var keys = Inputs.Where(p => p.Type.IsScalar()).Select(p => p.Name).ToArray();
        var slots = Regex.Matches(path, @"\{\**([\w]+)").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
        foreach (var key in slots)
        {
            var scalar = keys.Contains(key, StringComparer.OrdinalIgnoreCase);
            if (!scalar && !fields.Contains(key) || scalar && Contract && fields.Contains(key))
                throw Invalid($"Route key '{key}' must have one unambiguous source.");
        }
        if (Contract && keys.Except(slots, StringComparer.OrdinalIgnoreCase).Any())
            throw Invalid("Contract scalar arguments must be route keys.");
    }

    private static bool IsHttpResponse(ITypeSymbol type) => type.ToDisplayString() is
        "Microsoft.AspNetCore.Http.IResult" or "Monica.Core.Results.Abstractions.IResultEnvelope";

    private static bool Forbidden(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return Forbidden(array.ElementType);
        if (type is not INamedTypeSymbol named) return true;
        return named.Name is "HttpContext" or "IResult" or "IFormFile" or "IFormFileCollection" or "Stream" or "FileDownload" or "IAsyncEnumerable" or "IServiceProvider"
            || named.TypeKind == TypeKind.Interface && named.ContainingNamespace.ToDisplayString().StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
            || named.TypeArguments.Any(Forbidden);
    }

    private InvalidOperationException Invalid(string message) => new($"{Method.ToDisplayString()}: {message}");
}
