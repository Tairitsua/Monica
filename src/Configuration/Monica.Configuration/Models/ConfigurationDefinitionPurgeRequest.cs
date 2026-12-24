namespace Monica.Configuration.Models;

/// <summary>Terminal maintenance operation for a retired key that will not be reused.</summary>
public sealed record ConfigurationDefinitionPurgeRequest(string DefinitionKey, long ExpectedVersion);
