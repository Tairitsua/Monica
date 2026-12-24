using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.ObservableInstance.Models;
using Monica.Modules;

namespace Monica.Core.ObservableInstance.Services;

/// <summary>Only exception logs enter the store. Neither the provider nor its loggers resolve application services.</summary>
internal sealed class ExceptionMonitor(IOptions<ModuleExceptionMonitorOption> options) : ILoggerProvider, IExceptionMonitor
{
    private readonly ModuleExceptionMonitorOption _limits = options.Value;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string, string), Window> _windows = [];
    private readonly Window _unassigned = new(options.Value);
    private bool _overflow;
    private volatile bool _captureFailed;

    public ILogger CreateLogger(string categoryName) => new Observer(this, Limit(categoryName, 256));
    public void Dispose() { }

    public ExceptionWindow Read(string instanceId, string registrationId, bool includeDetails = false)
    {
        Window? window;
        lock (_gate)
        {
            if (!_windows.TryGetValue((instanceId, registrationId), out window))
                return new(0, _limits.MaxRetainedPerInstance, 0, 0, 0, 0, _overflow || _captureFailed, null, []);
        }
        return window.Read(includeDetails, _captureFailed);
    }

    internal ExceptionWindow ReadUnassigned() => _unassigned.Read(true, _captureFailed);

    public void Clear(string instanceId, string registrationId)
    {
        Window? window;
        lock (_gate) _windows.TryGetValue((instanceId, registrationId), out window);
        window?.Clear();
    }

    private Window? Resolve(Fields fields)
    {
        var id = fields.ChannelId ?? fields.ServiceId;
        var registration = fields.ChannelRegistration ?? fields.ServiceId;
        if (fields.Ambiguous || string.IsNullOrWhiteSpace(id) || id.Length > 512 ||
            !Guid.TryParseExact(registration, "N", out _) ||
            (fields.ChannelId is null) != (fields.ChannelRegistration is null) ||
            (fields.ChannelId is not null && fields.ServiceId is not null))
            return _unassigned;

        lock (_gate)
        {
            if (_windows.TryGetValue((id, registration), out var window)) return window;
            if (_windows.Count >= _limits.MaxInstances)
            {
                _overflow = true;
                return null;
            }
            return _windows[(id, registration)] = new Window(_limits);
        }
    }

    private sealed class Observer(ExceptionMonitor owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level is >= LogLevel.Warning and < LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is null || !IsEnabled(logLevel)) return;
            try
            {
                var fields = new Fields();
                if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    foreach (var pair in values) fields.Add(pair);
                owner.Resolve(fields)?.Add(exception, fields, category, logLevel, eventId);
            }
            catch (Exception)
            {
                // ILoggerFactory propagates provider failures. Never log recursively or mask the original outcome.
                owner._captureFailed = true;
            }
        }
    }

    private sealed class Fields
    {
        public string? ChannelId, ChannelRegistration, ServiceId, Template, OperationId, InvocationId, TraceId;
        public string? Direction, ComponentType, MessageId, ExecutionId;
        public int? StageIndex;
        public bool Ambiguous;

        public void Add(KeyValuePair<string, object?> pair)
        {
            var value = pair.Value switch { string s => s, Guid id => id.ToString("N"), _ => null };
            switch (pair.Key)
            {
                case "ChannelId": Assign(ref ChannelId, value); break;
                case "ChannelInstanceId": Assign(ref ChannelRegistration, value); break;
                case "InstanceId": Assign(ref ServiceId, value); break;
                case "MessageId": MessageId = Safe(value, 128); break;
                case "ExecutionId": ExecutionId = Safe(value, 128); break;
                case "Direction": Direction = Safe(value, 48); break;
                case "StageIndex" when pair.Value is int stage: StageIndex = stage; break;
                case "ComponentType": ComponentType = Safe(value, 256); break;
                case "OperationId": OperationId = Safe(value, 256); break;
                case "InvocationId": InvocationId = Safe(value, 128); break;
                case "TraceId" when value is { Length: 32 } && value.All(char.IsAsciiHexDigit): TraceId = value; break;
                case "{OriginalFormat}": Template = Safe(value, 512); break;
            }
        }

        private void Assign(ref string? field, string? value)
        {
            if (field is not null || value is null) Ambiguous = true;
            field = value;
        }
    }

    private sealed class Window(ModuleExceptionMonitorOption limits)
    {
        private readonly Lock _gate = new();
        private readonly Queue<ExceptionEvidence> _recent = new();
        private long _total, _cleared, _partial, _second;
        private int _details;
        private DateTime? _lastAt;

        public void Add(Exception exception, Fields fields, string category, LogLevel level, EventId eventId)
        {
            var activity = Activity.Current;
            var type = Limit(exception.GetType().FullName ?? exception.GetType().Name, 256);
            bool capture;
            lock (_gate)
            {
                var second = Environment.TickCount64 / 1000;
                if (_second != second) { _second = second; _details = 0; }
                capture = _details++ < limits.MaxDetailsPerSecond;
            }

            // Exception message and stack accessors may run user code. Never invoke them under the window lock.
            string? error = null;
            var message = string.Empty;
            var details = string.Empty;
            if (capture)
            {
                try
                {
                    details = Render(exception, out message, out error);
                }
                catch (Exception) { error = "Exception details unavailable."; }
            }
            else error = "Stack capture rate limit exceeded.";
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (error is not null) _partial++;
                if (_recent.Count == limits.MaxRetainedPerInstance) _recent.Dequeue();
                _lastAt = now;
                _recent.Enqueue(new(++_total, now, category, message, type, details, error,
                    activity?.TraceId.ToHexString() ?? fields.TraceId, activity?.SpanId.ToHexString(),
                    level, new EventId(eventId.Id, Safe(eventId.Name, 128)))
                {
                    Template = fields.Template, OperationId = fields.OperationId, InvocationId = fields.InvocationId,
                    MessageId = fields.MessageId, ExecutionId = fields.ExecutionId,
                    Direction = fields.Direction, StageIndex = fields.StageIndex, ComponentType = fields.ComponentType
                });
            }
        }

        public ExceptionWindow Read(bool includeDetails, bool incomplete)
        {
            lock (_gate)
                return new(_total, limits.MaxRetainedPerInstance, _recent.Count, _cleared,
                    _total - _cleared - _recent.Count, _partial, incomplete,
                    _lastAt, includeDetails ? _recent.ToArray() : []);
        }

        public void Clear()
        {
            lock (_gate)
            {
                _cleared += _recent.Count;
                _recent.Clear();
            }
        }
    }

    private static string Render(Exception exception, out string summary, out string? error)
    {
        const int MAX_LENGTH = 8192;
        summary = string.Empty;
        var result = new StringBuilder();
        var pending = new Stack<Exception>();
        pending.Push(exception);
        var truncated = false;
        for (var index = 0; index < 8 && pending.TryPop(out var current); index++)
        {
            if (index > 0) result.AppendLine().Append(" ---> ");
            var message = current.Message;
            truncated |= message.Length > 1024;
            var safe = Safe(message, 1024) ?? string.Empty;
            if (index == 0) summary = safe;
            result.Append(Limit(current.GetType().FullName ?? current.GetType().Name, 256))
                .Append(": ").AppendLine(safe);
            if (current.StackTrace is { } stack)
            {
                truncated |= stack.Length > MAX_LENGTH;
                result.Append(Safe(stack, MAX_LENGTH, stackTrace: true));
            }
            if (current is AggregateException aggregate)
            {
                var errors = aggregate.InnerExceptions;
                truncated |= errors.Count > 7;
                for (var i = Math.Min(7, errors.Count) - 1; i >= 0; i--) pending.Push(errors[i]);
            }
            else if (current.InnerException is { } inner) pending.Push(inner);
            if (result.Length >= MAX_LENGTH) break;
        }
        error = truncated || result.Length > MAX_LENGTH || pending.Count > 0 ? "Exception details truncated." : null;
        return result.ToString(0, Math.Min(result.Length, MAX_LENGTH));
    }

    private static string Limit(string text, int limit) => text.Length > limit ? text[..limit] : text;

    private static string? Safe(string? text, int limit, bool stackTrace = false)
    {
        if (text is null) return null;
        var value = Limit(text, limit);
        return value.Contains("password", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("pwd=", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
               (!stackTrace && value.Contains("token", StringComparison.OrdinalIgnoreCase)) ||
               value.Contains("token=", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("authorization", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("bearer ", StringComparison.OrdinalIgnoreCase)
            ? "[redacted]" : value;
    }
}
