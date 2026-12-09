namespace Monica.SignalR.Annotations;

/// <summary>Excludes a method or parameter from SignalR Swagger documentation.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Parameter)]
public sealed class SignalRHiddenAttribute : Attribute;
