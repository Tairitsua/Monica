using System.Buffers;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Primitives;
using Monica.ApplicationModel.Models;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.Results;

namespace Monica.WebApi.ApplicationEndpoints;

internal sealed class OperationInputPlan
{
    private readonly JsonSerializerOptions _json;
    private readonly Argument[] _scalars;
    private readonly Argument? _payload;
    private readonly Argument[]? _rpcArguments;
    private readonly Field[] _fields;
    private readonly int _argumentCount;

    public OperationInputPlan(ApplicationOperationDefinition operation, OperationHttpBinding transport,
        JsonSerializerOptions json)
    {
        _json = json;
        var route = RoutePatternFactory.Parse(transport.Route);
        var routeNames = route.Parameters.Select(parameter => parameter.Name)
            .ToDictionary(name => name, StringComparer.OrdinalIgnoreCase);
        var internalRpc = transport == operation.InternalRpcBinding;
        var parameters = (internalRpc ? operation.Declaration : operation.Binding!.Method).GetParameters();
        _argumentCount = parameters.LastOrDefault()?.ParameterType == typeof(CancellationToken)
            ? parameters.Length - 1 : parameters.Length;
        if (transport.ParameterSources.Count != _argumentCount)
            throw new InvalidOperationException(
                $"HTTP binding for '{operation.OperationId}' must supply one source per input parameter.");
        if (internalRpc) _rpcArguments = new Argument[_argumentCount];
        var nullability = new NullabilityInfoContext();
        var scalars = new List<Argument>();
        for (var position = 0; position < _argumentCount; position++)
        {
            var parameter = parameters[position];
            var source = transport.ParameterSources[position];
            var type = parameter.ParameterType;
            var isScalar = source is OperationParameterSource.Route or OperationParameterSource.Query;
            var name = source == OperationParameterSource.Route ? routeNames[parameter.Name!] : parameter.Name!;
            var required = (internalRpc || !parameter.HasDefaultValue) &&
                nullability.Create(parameter).ReadState == NullabilityState.NotNull;
            var argument = new Argument(position, name, type, source, isScalar ? ScalarReader.Create(type) : null,
                required, parameter.HasDefaultValue ? parameter.DefaultValue : null);
            if (_rpcArguments is not null)
                _rpcArguments[position] = argument;
            else if (isScalar)
                scalars.Add(argument);
            else
                _payload = argument;
        }

        _scalars = scalars.ToArray();
        _fields = _payload is { Source: OperationParameterSource.QueryObject or OperationParameterSource.Form } payload
            && !IsFile(payload.Type)
            ? _json.GetTypeInfo(payload.Type).Properties
                .Where(property => property.AttributeProvider is MemberInfo && (property.Get is not null || property.Set is not null))
                .Select(property =>
                {
                    var member = (MemberInfo)property.AttributeProvider!;
                    var formName = member.GetCustomAttributes(inherit: true).OfType<IFromFormMetadata>().LastOrDefault()?.Name;
                    var required = property.IsRequired || member.IsDefined(typeof(RequiredAttribute), inherit: true);
                    return new Field(property, member, formName ?? property.Name,
                        ScalarReader.Create(property.PropertyType), required);
                }).ToArray()
            : [];
    }

    public IReadOnlyList<Argument> Scalars => _scalars;
    public Argument? Payload => _payload;
    public IReadOnlyList<Field> Fields => _fields;

    public async Task<object?[]> BindAsync(HttpContext context)
    {
        if (context.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false })
            throw new BindingRejection(ResultStatus.BadRequest);

        var request = context.Request;
        var arguments = new object?[_argumentCount];
        if (_rpcArguments is not null)
        {
            if (_rpcArguments.Length == 0) return arguments;
            if (!request.HasJsonContentType())
                throw new BindingRejection(ResultStatus.UnsupportedMediaType);

            var body = await request.ReadFromJsonAsync<JsonElement>(_json, context.RequestAborted);
            if (body.ValueKind != JsonValueKind.Object) throw Required("");
            foreach (var argument in _rpcArguments)
            {
                // The generated proxy applies C# defaults and always emits each declared argument.
                if (!body.TryGetProperty(argument.Name, out var field)) throw Required(argument.Name);
                var value = field.Deserialize(argument.Type, _json);
                arguments[argument.Position] = value is null && argument.Required ? throw Required(argument.Name) : value;
            }
            return arguments;
        }

        foreach (var argument in _scalars)
        {
            var value = argument.Source == OperationParameterSource.Route
                ? RouteValue(request, argument.Name)
                : request.Query[argument.Name].FirstOrDefault();
            arguments[argument.Position] = value is null
                ? argument.Required ? throw Required(argument.Name) : argument.DefaultValue
                : ReadScalar(argument.Reader!, value, argument.Type, argument.Name);
        }

        if (_payload is { } payload)
        {
            arguments[payload.Position] = payload.Source switch
            {
                OperationParameterSource.Body => await ReadBodyAsync(request, payload),
                OperationParameterSource.Form => await ReadFormAsync(request, payload),
                OperationParameterSource.QueryObject => ReadFields(request, payload, null),
                _ => throw new InvalidOperationException($"Operation input source '{payload.Source}' was not resolved.")
            };
        }

        return arguments;
    }

    private async Task<object?> ReadBodyAsync(HttpRequest request, Argument payload)
    {
        var canHaveBody = request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? request.ContentLength != 0;
        if (!canHaveBody)
            return payload.Required ? throw Required("") : payload.DefaultValue;

        if (!request.HasJsonContentType())
            throw new BindingRejection(ResultStatus.UnsupportedMediaType);

        var value = await request.ReadFromJsonAsync(payload.Type, _json, request.HttpContext.RequestAborted);
        return value is null && payload.Required ? throw Required("") : value;
    }

    private async Task<object?> ReadFormAsync(HttpRequest request, Argument payload)
    {
        if (!request.HasFormContentType)
            throw new BindingRejection(ResultStatus.UnsupportedMediaType);

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
        }
        catch (InvalidDataException)
        {
            throw new BindingRejection(ResultStatus.BadRequest,
                new ResultFieldError("", "invalid_format", "Enter valid form data."));
        }

        if (!IsFile(payload.Type)) return ReadFields(request, payload, form);
        var file = ReadFiles(form.Files, payload.Name, payload.Type);
        return file is null && payload.Required ? throw Required(payload.Name) : file;
    }

    private object? ReadFields(HttpRequest request, Argument payload, IFormCollection? form)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var field in _fields)
            {
                if (IsFile(field.Property.PropertyType)) continue;
                var name = form is null ? field.Property.Name : field.FormName;
                var values = form is null ? request.Query[name] : form[name];
                if (values.Count == 0 && !name.Equals(field.Member.Name, StringComparison.OrdinalIgnoreCase))
                    values = form is null ? request.Query[field.Member.Name] : form[field.Member.Name];
                if (values.Count > 0)
                    WriteValues(writer, field, values);
            }
            writer.WriteEndObject();
        }

        var value = JsonSerializer.Deserialize(buffer.WrittenSpan, payload.Type, _json);
        if (form is null || value is null)
            return value;
        foreach (var field in _fields)
        {
            var type = field.Property.PropertyType;
            if (IsFile(type) && field.Property.Set is { } set)
            {
                var files = ReadFiles(form.Files, field.FormName, type);
                if (files is null && !field.FormName.Equals(field.Member.Name, StringComparison.OrdinalIgnoreCase))
                    files = ReadFiles(form.Files, field.Member.Name, type);
                if (files is not null)
                    set(value, files);
                else if (field.Required)
                    throw Required(field.FormName);
            }
        }
        return value;
    }

    private void WriteValues(Utf8JsonWriter writer, Field field, StringValues values)
    {
        var type = field.Property.PropertyType;
        var name = field.Property.Name;
        writer.WritePropertyName(name);
        if (field.Reader is { } scalar)
        {
            var parsed = ReadScalar(scalar, values[0]!, type, name);
            JsonSerializer.Serialize(writer, parsed, type, _json);
            return;
        }

        if (GetElementType(type) is { } elementType && ScalarReader.Create(elementType) is { } elementReader)
        {
            writer.WriteStartArray();
            foreach (var value in values)
                JsonSerializer.Serialize(writer, ReadScalar(elementReader, value!, elementType, name), elementType, _json);
            writer.WriteEndArray();
            return;
        }

        using var document = JsonDocument.Parse(values[0]!);
        document.RootElement.WriteTo(writer);
    }

    private object? ReadScalar(ScalarReader reader, string value, Type type, string path)
    {
        try
        {
            return reader.Read(value);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException or NotSupportedException)
        {
            var unwrapped = Nullable.GetUnderlyingType(type) ?? type;
            if (unwrapped == typeof(DateTime))
                throw new BindingRejection(ResultStatus.BadRequest, new ResultFieldError(path, "invalid_date_time",
                    "Enter a date and time, for example 2026-09-15 14:30:00."));

            if (unwrapped.IsEnum)
            {
                try
                {
                    return JsonSerializer.Deserialize(JsonSerializer.Serialize(value), type, _json);
                }
                catch (JsonException)
                {
                    // An unknown enum name is a field error, irrespective of its configured wire format.
                }
            }

            throw new BindingRejection(ResultStatus.BadRequest, new ResultFieldError(path, "invalid_value", "Enter a valid value."));
        }
    }

    private static string? RouteValue(HttpRequest request, string name) =>
        request.RouteValues.TryGetValue(name, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

    private static BindingRejection Required(string name) =>
        new(ResultStatus.BadRequest, new ResultFieldError(name, "required", "A value is required."));

    internal static Type? GetElementType(Type type) => type.IsArray ? type.GetElementType() :
        type.GetInterfaces().Prepend(type).FirstOrDefault(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

    internal static bool IsFile(Type type) =>
        type == typeof(IFormFile) || type == typeof(IFormFileCollection) || type == typeof(IFormFile[]);

    private static object? ReadFiles(IFormFileCollection files, string name, Type type)
    {
        if (type == typeof(IFormFile)) return files.GetFile(name);
        var matches = files.GetFiles(name);
        if (matches.Count == 0) return null;
        if (type == typeof(IFormFile[])) return matches.ToArray();
        var collection = new FormFileCollection();
        collection.AddRange(matches);
        return collection;
    }

    internal sealed record Argument(int Position, string Name, Type Type, OperationParameterSource Source, ScalarReader? Reader,
        bool Required, object? DefaultValue);

    internal sealed record Field(JsonPropertyInfo Property, MemberInfo Member, string FormName,
        ScalarReader? Reader, bool Required);

    internal sealed record ScalarReader(Func<string, object?> Read)
    {
        public static ScalarReader? Create(Type type)
        {
            var nullableType = Nullable.GetUnderlyingType(type);
            type = nullableType ?? type;
            if (type == typeof(string)) return new(value => value);
            var converter = TypeDescriptor.GetConverter(type);
            if (!converter.CanConvertFrom(typeof(string))) return null;
            return new(value =>
            {
                if (nullableType is not null && value.Length == 0) return null;
                if (type == typeof(DateTime))
                    return DateTimeWireFormat.TryParse(value, out var date) ? date : throw new FormatException();
                return converter.ConvertFromInvariantString(value);
            });
        }
    }

    internal sealed class BindingRejection(ResultStatus status, ResultFieldError? field = null) : Exception
    {
        public ResultStatus Status { get; } = status;
        public ResultFieldError? Field { get; } = field;
    }
}
