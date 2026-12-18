namespace Monica.Application.Abstractions;

/// <summary>Identifies a role-owned application service. The generated binding owns activation.</summary>
/// <remarks>Declare collaborators on the concrete constructor. Business callers inject the generated domain API.</remarks>
public abstract class ApplicationService;

/// <summary>Implements one HTTP write. Declare one public action ending in Async and its full PublicHttp route.</summary>
public abstract class CommandHandler : ApplicationService;

/// <summary>Implements one write declared by the domain command API. Public HTTP exposure is optional.</summary>
/// <typeparam name="TApi">The command API containing the matching method name, parameters and return type.</typeparam>
public abstract class CommandHandler<TApi> : CommandHandler where TApi : class;

/// <summary>Implements one HTTP read. Declare one public action ending in Async and its full PublicHttp route.</summary>
public abstract class QueryHandler : ApplicationService;

/// <summary>Implements one read declared by the domain query API. Public HTTP exposure is optional.</summary>
/// <typeparam name="TApi">The query API containing the matching method name, parameters and return type.</typeparam>
public abstract class QueryHandler<TApi> : QueryHandler where TApi : class;

/// <summary>Groups HTTP operations for a single resource. Each entry declares its own intent and full route.</summary>
public abstract class ResourceService : ApplicationService;
