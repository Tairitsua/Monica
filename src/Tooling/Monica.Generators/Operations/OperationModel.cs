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

    internal static ITypeSymbol? ElementType(this ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String) return null;
        if (type is IArrayTypeSymbol array) return array.ElementType;
        if (type is not INamedTypeSymbol named) return null;
        return named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            ? named.TypeArguments[0]
            : named.AllInterfaces.FirstOrDefault(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
    }

    internal static bool IsFormFile(this ITypeSymbol type) =>
        type.ToDisplayString().TrimEnd('?') is "Microsoft.AspNetCore.Http.IFormFile"
            or "Microsoft.AspNetCore.Http.IFormFileCollection" or "Microsoft.AspNetCore.Http.IFormFile[]";

    internal static bool IsFieldObject(this ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } &&
               type.ElementType() is null && type.SpecialType != SpecialType.System_Object &&
               type.ToDisplayString().TrimEnd('?') is not ("System.Uri" or "System.TimeSpan");
    }

    internal static INamedTypeSymbol? ApplicationServiceBase(this INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
            if (current.Name is "CommandHandler" or "QueryHandler" or "ResourceService" or "ApplicationService" &&
                current.ContainingNamespace.ToDisplayString() == "Monica.Application.Abstractions")
                return current;
        return null;
    }

    internal static AttributeData? Operation(this IMethodSymbol method) =>
        method.Attr("Operation") ?? method.Attr("CommandOperation") ?? method.Attr("QueryOperation");

    internal static bool HasAnnotations(this IMethodSymbol method) =>
        method.Operation() != null || method.Attr("PublicHttp") != null || method.Attr("LocalOnly") != null;

    internal static string Id(IMethodSymbol method, string domain, string intent, bool resource = false)
    {
        if (method.Operation().Named("Id") is string id) return id;
        var action = method.Name;
        if (action.EndsWith("Async", StringComparison.Ordinal)) action = action.Substring(0, action.Length - 5);
        if (!resource) return $"{domain}.{intent}.{action}";
        var subject = method.ContainingType.Name;
        if (subject.StartsWith("Resource", StringComparison.Ordinal)) subject = subject.Substring("Resource".Length);
        return $"{domain}.{intent}.{subject}.{action}";
    }

    internal static IEnumerable<IMethodSymbol> Methods(INamedTypeSymbol t) =>
        t.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsImplicitlyDeclared);
}

/// <summary>One declared method and its optional role-local execution target.</summary>
internal sealed class OperationModel
{
    internal string Id { get; }
    internal string Domain { get; }
    internal string Role { get; }
    internal IMethodSymbol Method { get; }
    internal IMethodSymbol? Implementation { get; }
    internal ITypeSymbol Result { get; }
    internal string Intent { get; }
    internal bool Active { get; }
    internal bool Stream { get; }
    internal bool Contract => Method.ContainingType.TypeKind == TypeKind.Interface;
    internal bool InternalRpc => Contract && Method.Attr("LocalOnly") == null;
    internal OperationTransport? PublicHttp { get; }
    internal ImmutableArray<IParameterSymbol> Inputs { get; }

    internal OperationModel(IMethodSymbol method, IMethodSymbol? implementation, string domain, string role,
        string intent, bool resource = false)
    {
        Method = method;
        Implementation = implementation;
        Domain = domain;
        Role = role;
        Intent = intent;
        Id = Symbols.Id(method, domain, intent, resource);
        if (!Regex.IsMatch(Id, @"\A[\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)*\z"))
            throw Invalid("The operation ID must contain non-empty path-safe segments.");

        var owner = method.ContainingType;
        var api = owner.Attr("ApplicationContract");
        if (api.Named("Placement") is int placement && placement is not (0 or 1) ||
            method.Operation().Named("Placement") is int methodPlacement && methodPlacement is not (0 or 1))
            throw Invalid("Unknown operation placement.");
        Active = !Contract || api.Named("Placement") is 1 || method.Operation().Named("Placement") is 1;
        if (!resource && (!method.Name.EndsWith("Async", StringComparison.Ordinal) || method.Name.Length == 5))
            throw Invalid("Use an action name ending in Async for a handler or API method.");
        ValidateMethod(method);
        if (Contract)
        {
            if (!method.IsAbstract || method.Attr("CommandOperation") != null || method.Attr("QueryOperation") != null ||
                method.Attr("PublicHttp") != null)
                throw Invalid("Declare an abstract API method. Its interface supplies intent and its handler owns PublicHttp.");
            if (implementation != null)
            {
                ValidateMethod(implementation);
                if (implementation.Operation() != null)
                    throw Invalid("Declare Id and Placement on the API method only.");
            }
        }
        if (implementation != null)
        {
            if (implementation.Attr("LocalOnly") != null)
                throw Invalid("Declare LocalOnly on the API method only.");
            var http = implementation.GetAttributes().Where(a =>
                a.AttributeClass?.ToDisplayString() == Symbols.Annotations + "PublicHttpAttribute").ToArray();
            if (http.Length > 1 || !Contract && http.Length == 0)
                throw Invalid("HTTP-only handlers and resource methods require exactly one PublicHttp.");
            if (http.Length != 0 && Contract && !InternalRpc)
                throw Invalid("LocalOnly API methods cannot be exposed over HTTP.");
        }

        Inputs = method.Parameters.Where(p => !p.IsCancellation()).ToImmutableArray();
        if (Inputs.Any(p => p.Type.IsRefLikeType || p.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer
                || p.Type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr))
            throw Invalid("Operation arguments must be representable as ordinary managed values.");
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
        if (Stream && UsesAutomaticTransaction(method, intent == "Command"))
            throw Invalid("Streaming operations cannot use an automatic transaction. Enumeration outlives the pipeline.");

        if (implementation?.Attr("PublicHttp") is { } binding)
            PublicHttp = new OperationTransport(this, binding);
    }

    private void ValidateMethod(IMethodSymbol method)
    {
        if (method.DeclaredAccessibility != Accessibility.Public || method.IsStatic || method.IsGenericMethod ||
            method.ReturnsByRef || method.ReturnsByRefReadonly || method.Parameters.Any(p => p.IsParams || p.RefKind != RefKind.None) ||
            method.Parameters.Take(Math.Max(0, method.Parameters.Length - 1)).Any(p => p.IsCancellation()) ||
            Symbols.Methods(method.ContainingType).Count(m => m.Name == method.Name) != 1)
            throw Invalid("Use one public instance method without overloads, generics, ref, out, params or non-final cancellation.");
    }

    private static bool UsesAutomaticTransaction(IMethodSymbol method, bool defaultAutomatic)
    {
        // Match the inherited method attributes used by ExecutionDescriptor.
        for (IMethodSymbol? current = method; current != null; current = current.OverriddenMethod)
        {
            var transaction = current.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "Monica.Core.Execution.ExecutionTransactionAttribute");
            if (transaction != null) return transaction.Argument(0) != "Inherit";
        }
        return defaultAutomatic;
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

    internal InvalidOperationException Invalid(string message) => new($"{Method.ToDisplayString()}: {message}");
}
