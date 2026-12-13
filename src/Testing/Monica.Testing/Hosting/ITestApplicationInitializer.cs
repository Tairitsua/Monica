namespace Monica.Testing.Hosting;

/// <summary>
/// Initializes a built test host before Monica middleware, endpoints and hosted services start.
/// Initializers run sequentially in registration order in one dedicated scope disposed before startup.
/// </summary>
public interface ITestApplicationInitializer
{
    /// <summary>Completes scenario setup or fails host creation. The token belongs to the caller of CreateAsync.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);
}
