using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Monica.Generators.Operations;

/// <summary>Validates the public route subset once and assigns a source to each non-cancellation argument.</summary>
internal sealed class OperationTransport
{
    // Whole segments only. Inline constraints belong to ASP.NET Core, never to the outgoing path.
    private static readonly Regex Slot = new(
        @"^\{(?<stars>\*{0,2})(?<name>[\p{L}_][\w]*)(?::[\w-]+(?:\([^{}?/:=]*\))?)*(?:(?<optional>\?)|=(?<default>[^{}?/#]+))?\}$",
        RegexOptions.CultureInvariant);

    internal string Verb { get; }
    internal string Path { get; }
    internal string Binding { get; }
    internal string[] Sources { get; }
    internal List<(string Text, int? Index, bool Optional, string? Default, bool KeepSlashes)> Segments { get; } = [];

    internal OperationTransport(OperationModel operation, AttributeData? http)
    {
        Verb = http is null ? "POST" : http.Argument(0)?.ToUpperInvariant()
            ?? throw operation.Invalid("Unknown HTTP verb.");
        var prefix = operation.Contract ? "" : operation.Method.ContainingType.Attr("OperationGroup").Argument(0) ?? "";
        Path = http is null ? "_monica/internal/v1/" + operation.Id
            : (prefix.Trim('/') + "/" + (http.Argument(1) ?? "").Trim('/')).Trim('/');
        if (http is not null && (Path.StartsWith("_monica/", StringComparison.OrdinalIgnoreCase)
            || Path.Contains("..") || Path.Contains("://") || Path.Contains("//") || Path.Contains("\\")))
            throw operation.Invalid("Use a relative application route outside the reserved prefix.");
        Binding = http.Named("Binding") switch
        {
            null or 0 => Verb is "GET" or "DELETE" ? "Query" : "Body",
            1 => "Query",
            2 => "Body",
            3 => "Form",
            _ => throw operation.Invalid("Unknown request binding.")
        };
        Sources = new string[operation.Inputs.Length];
        ParseRoute(operation);
        var rest = operation.Inputs.Where(p => Sources[p.Ordinal] is null).ToArray();
        if (Binding == "Form" && (operation.Contract || rest.Length != 1))
            throw operation.Invalid("Form requires one HTTP-only form object or file.");
        if (Binding == "Query" && rest.All(p => p.Type.IsScalar()))
        {
            foreach (var p in rest) Sources[p.Ordinal] = "Query";
            return;
        }
        if (rest.Length == 0) return;
        if (rest.Length != 1 || rest[0].Type.IsScalar())
            throw operation.Invalid(Binding == "Query"
                ? "Use individual simple query arguments or one query object, without mixing them."
                : "Supply one input object outside the route. Use Binding = ApiRequestBinding.Query for simple query arguments.");
        var input = rest[0];
        if (Binding == "Form" && !input.Type.IsFormFile() && !input.Type.IsFieldObject())
            throw operation.Invalid("Use a form object or an ASP.NET Core file input.");
        if (Binding != "Form" && (input.Type.IsFormFile() || input.Type.ElementType()?.IsFormFile() == true))
            throw operation.Invalid("Upload files with a form binding.");
        if (Binding == "Query" && !input.Type.IsFieldObject())
            throw operation.Invalid("Expand a query object with named fields. Collections belong on fields or in a JSON body.");
        Sources[input.Ordinal] = Binding == "Query" ? "QueryObject" : Binding;
    }

    private void ParseRoute(OperationModel operation)
    {
        if (Path.Length == 0) return;
        var parts = Path.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.IndexOfAny(['{', '}', '?', '#']) < 0)
            {
                Segments.Add((part, null, false, null, false));
                continue;
            }
            var match = Slot.Match(part);
            if (!match.Success)
                throw operation.Invalid($"Unsupported route segment '{part}'. Use a literal or one complete placeholder.");
            var name = match.Groups["name"].Value;
            var candidates = operation.Inputs.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length != 1 || !candidates[0].Type.IsScalar() || Sources[candidates[0].Ordinal] is not null)
                throw operation.Invalid($"Route key '{name}' requires one unique simple method parameter of the same name.");
            var parameter = candidates[0];
            var stars = match.Groups["stars"].Length;
            var optional = match.Groups["optional"].Success;
            var fallback = match.Groups["default"].Success ? match.Groups["default"].Value : null;
            if ((stars > 0 || optional) && i != parts.Length - 1 ||
                stars > 0 && (optional || fallback is not null || parameter.Type.SpecialType != SpecialType.System_String))
                throw operation.Invalid($"Use a final optional segment or a final string catch-all for '{name}'.");
            Sources[parameter.Ordinal] = "Route";
            Segments.Add((part, parameter.Ordinal, optional || stars > 0, fallback, stars == 2));
        }
    }
}
