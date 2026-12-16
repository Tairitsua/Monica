using Monica.Core.DependencyInjection.Abstractions;

namespace Monica.Application.Abstractions;

/// <summary>
/// Marks shared application-service infrastructure, including request handlers and CRUD services.
/// </summary>
public interface IApplicationService;

/// <summary>
/// Identifies application services and requests transient registration by convention.
/// </summary>
/// <remarks>
/// Declare dependencies on the concrete service's constructor.
/// Use <see cref="ApplicationRequestHandler{TRequest,TResponse}"/> for a single mediator request or a CRUD
/// application service for a multi-method HTTP boundary. This base alone does not define an execution boundary.
/// </remarks>
public abstract class ApplicationService : IApplicationService, ITransientDependency;
