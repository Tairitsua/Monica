namespace Monica.Application.Abstractions;

/// <summary>Identifies a domain service for transient registration by the application module.</summary>
/// <remarks>Declare dependencies on the concrete constructor. Explicit host registrations take precedence.</remarks>
public abstract class DomainService;
