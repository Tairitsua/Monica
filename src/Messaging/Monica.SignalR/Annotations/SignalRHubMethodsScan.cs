namespace Monica.SignalR.Annotations;

/// <summary>Determines which business methods are eligible for SignalR Swagger documentation.</summary>
public enum SignalRHubMethodsScan
{
    /// <summary>Only methods declared by the annotated type are eligible.</summary>
    DeclaredOnly,
    /// <summary>Also includes inherited business methods, but never framework lifecycle methods.</summary>
    IncludeInherited
}
