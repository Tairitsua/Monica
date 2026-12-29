using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace Monica.DataChannel.Pipeline;

internal abstract class ChannelStep
{
    private ObjectFactory _factory = null!;
    private object?[]? _arguments;
    internal int? CaptureCapacity { get; private set; }
    internal bool IsFilter { get; private set; }
    internal abstract Type Input { get; }
    internal abstract Type Output { get; }
    private ParameterInfo[] _dependencies = [];
    internal void ValidateServices(IServiceProviderIsService registry)
    {
        foreach (var parameter in _dependencies)
        {
            if (!parameter.HasDefaultValue && !parameter.IsDefined(typeof(FromKeyedServicesAttribute))
                && !registry.IsService(parameter.ParameterType))
                throw new InvalidOperationException($"Missing service {parameter.ParameterType} for {ComponentType}.");
        }
    }
    internal IChannelMiddlewareOptions? Options { get; private set; }
    internal Type ComponentType { get; private set; } = null!;
    internal object Activate(IServiceProvider services) => _factory(services, _arguments);
    internal abstract ValueTask<StepResult> InvokeAsync(object instance, object? value, ChannelContext context, CancellationToken token);

    internal static ChannelStep Compile(Type type, IChannelMiddlewareOptions? options, bool receiver, bool allowFilter)
    {
        var contracts = type.GetInterfaces().Where(contract => contract.IsGenericType && (receiver
            ? contract.GetGenericTypeDefinition() == typeof(IChannelReceiver<>)
            : contract.GetGenericTypeDefinition() == typeof(IChannelMiddleware<,>)
                || contract.GetGenericTypeDefinition() == typeof(IChannelFilter<>))).ToArray();
        if (type.IsAbstract || type.ContainsGenericParameters || contracts.Length != 1)
            throw new ArgumentException($"{type.Name} must be concrete and implement exactly one applicable channel contract.");
        var contract = contracts[0];
        var filter = contract.GetGenericTypeDefinition() == typeof(IChannelFilter<>);
        if (filter && !allowFilter) throw new ArgumentException("Filters are allowed only on ToLocal deliveries.");
        var constructors = type.GetConstructors();
        var marked = constructors.Where(c => c.IsDefined(typeof(ActivatorUtilitiesConstructorAttribute))).ToArray();
        var candidates = marked.Length == 0 ? constructors : marked;
        var optionType = options?.GetType();
        bool Matches(ConstructorInfo constructor)
        {
            var parameters = constructor.GetParameters().Where(p => typeof(IChannelMiddlewareOptions).IsAssignableFrom(p.ParameterType)).ToArray();
            return optionType is null ? parameters.Length == 0 :
                parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(optionType);
        }
        var matching = candidates.Where(Matches).ToArray();
        if (matching.Length == 0)
            throw new ArgumentException($"Constructor on {type.Name} does not match local options {optionType?.Name ?? "(none)"}.");
        options?.Validate();
        var factory = ActivatorUtilities.CreateFactory(type, optionType is null ? [] : [optionType]);
        var implementation = receiver ? typeof(Receive<>) : filter ? typeof(Filter<>) : typeof(Transform<,>);
        var step = (ChannelStep)Activator.CreateInstance(implementation.MakeGenericType(contract.GenericTypeArguments))!;
        step.ComponentType = type;
        step.Options = options;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Middlewares.MessageDebugger<>)
            && options is Middlewares.CaptureOptions capture)
            step.CaptureCapacity = capture.MaxMessages;
        step.IsFilter = filter;
        if (matching.Length == 1)
            step._dependencies = matching[0].GetParameters().Where(p => !typeof(IChannelMiddlewareOptions).IsAssignableFrom(p.ParameterType)).ToArray();
        step._factory = factory;
        step._arguments = options is null ? null : [options];
        return step;
    }

    private sealed class Transform<TIn, TOut> : ChannelStep
    {
        internal override Type Input => typeof(TIn);
        internal override Type Output => typeof(TOut);
        internal override async ValueTask<StepResult> InvokeAsync(object instance, object? value, ChannelContext context, CancellationToken token) =>
            new(await ((IChannelMiddleware<TIn, TOut>)instance).InvokeAsync((TIn)value!, context, token), default);
    }

    private sealed class Filter<T> : ChannelStep
    {
        internal override Type Input => typeof(T);
        internal override Type Output => typeof(T);
        internal override async ValueTask<StepResult> InvokeAsync(object instance, object? value, ChannelContext context, CancellationToken token) =>
            new(value, await ((IChannelFilter<T>)instance).EvaluateAsync((T)value!, context, token));
    }

    private sealed class Receive<T> : ChannelStep
    {
        internal override Type Input => typeof(T);
        internal override Type Output => typeof(T);
        internal override async ValueTask<StepResult> InvokeAsync(object instance, object? value, ChannelContext context, CancellationToken token)
        {
            await ((IChannelReceiver<T>)instance).ReceiveAsync((T)value!, context, token);
            return default;
        }
    }
}

internal readonly record struct StepResult(object? Message, FilterResult Filter);
