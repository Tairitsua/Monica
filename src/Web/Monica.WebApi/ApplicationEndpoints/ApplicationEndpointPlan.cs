using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Execution.Http;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Core.Results.Services;

namespace Monica.WebApi.ApplicationEndpoints;

internal sealed class ApplicationEndpointPlan
{
    private readonly IOperationExecutionBinding _executor;
    private readonly JsonSerializerOptions _json;

    public ApplicationEndpointPlan(ApplicationOperationDefinition operation, OperationHttpBinding binding,
        IOperationExecutionBinding executor, JsonSerializerOptions json)
    {
        Operation = operation;
        Binding = binding;
        _executor = executor;
        _json = json;
        Input = new OperationInputPlan(operation, binding, json);
        var type = operation.Declaration.ReturnType;
        ResponseType = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
            ? type.GetGenericArguments()[0] : type;
        IsStream = ResponseType.IsGenericType && ResponseType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>);
        DeclarationMetadata =
        [
            .. operation.ContractMethod?.DeclaringType?.GetCustomAttributes(inherit: false) ?? [],
            .. executor.ImplementationType.GetCustomAttributes(inherit: true),
            .. operation.ContractMethod?.GetCustomAttributes(inherit: false) ?? [],
            .. executor.Method.GetCustomAttributes(inherit: true)
        ];
        Tags = DeclarationMetadata.OfType<OperationGroupAttribute>().LastOrDefault()?.Tags ?? [];
    }

    public ApplicationOperationDefinition Operation { get; }
    public OperationHttpBinding Binding { get; }
    public OperationInputPlan Input { get; }
    public Type ResponseType { get; }
    public bool IsStream { get; }
    public object[] DeclarationMetadata { get; }
    public string[] Tags { get; }

    public async Task InvokeAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var trace = services.GetService<IApplicationEndpointTracing>()?.Begin(context, Operation.OperationId,
            Binding.TransportBindingId);

        try
        {
            object?[] arguments;
            try
            {
                arguments = await Input.BindAsync(context);
            }
            catch (OperationInputPlan.BindingRejection failure)
            {
                var envelope = services.GetRequiredService<IRequestRejectionFactory>().FromBindingErrors(context,
                    failure.Field is { } field ? [field] : [], failure.Status);
                await WriteEnvelopeAsync(context, envelope.ToResult(), trace);
                return;
            }
            catch (BadHttpRequestException failure)
            {
                var envelope = services.GetRequiredService<IRequestRejectionFactory>().FromBadRequest(context, failure);
                await WriteEnvelopeAsync(context, envelope.ToResult(), trace);
                return;
            }
            catch (JsonException failure)
            {
                var envelope = services.GetRequiredService<IRequestRejectionFactory>().FromBadRequest(context,
                    new BadHttpRequestException("The request JSON is invalid.", StatusCodes.Status400BadRequest, failure));
                await WriteEnvelopeAsync(context, envelope.ToResult(), trace);
                return;
            }

            var invocationId = Guid.NewGuid();
            using var routing = services.GetService<IApplicationOperationAdmissionPolicy>()?.EnterExecutionScope(invocationId);
            var result = await _executor.ExecuteAsync(services, arguments, context.RequestAborted, invocationId);
            // An authorized routing behavior can stream an upstream HTTP response directly.
            if (context.Response.HasStarted)
            {
                trace?.Complete();
                return;
            }
            switch (result)
            {
                case Result<FileDownload> download when download.IsSuccess() && download.Data is { } file:
                    context.Response.StatusCode = ResultHttpProjection.GetStatusCode(download);
                    await TypedResults.Stream(file.Content, file.ContentType, file.FileName).ExecuteAsync(context);
                    trace?.Complete();
                    break;
                case Result<FileDownload> download:
                    await WriteEnvelopeAsync(context, download.WithoutData(), trace);
                    break;
                case IResultEnvelope envelope:
                    await WriteEnvelopeAsync(context, envelope, trace);
                    break;
                case IResult httpResult:
                    await httpResult.ExecuteAsync(context);
                    trace?.Complete();
                    break;
                case not null when IsStream:
                    await context.Response.WriteAsJsonAsync(result, ResponseType, _json,
                        cancellationToken: context.RequestAborted);
                    trace?.Complete();
                    break;
                default:
                    throw new InvalidOperationException($"Operation '{Operation.OperationId}' returned an unsupported HTTP response.");
            }
        }
        catch (Exception exception)
        {
            trace?.Fail(exception);
            throw;
        }
    }

    private static Task WriteEnvelopeAsync(HttpContext context, IResultEnvelope envelope, IApplicationEndpointTrace? trace)
    {
        trace?.Complete(envelope);
        return ResultHttpProjection.ToMinimalApiResult(envelope).ExecuteAsync(context);
    }
}
