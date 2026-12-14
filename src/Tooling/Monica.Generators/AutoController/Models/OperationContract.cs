namespace Monica.Generators.AutoController.Models;

internal enum OperationExposure { PublishedInternal, PublishedHttp, HttpOnly }

internal sealed record HttpTransport(string HttpMethod, string ControllerRoute, string RelativeRoute, string Binding)
{
    public string CompleteRoute => $"{ControllerRoute}/{RelativeRoute}";
}

/// <summary>Stable operation identity, optional public mapping and the single effective wire contract.</summary>
internal sealed record OperationContract(
    string RequestDisplayName,
    string RequestTypeName,
    string ResultTypeName,
    string ResultRuntimeTypeName,
    string Domain,
    string ContractNamespaceRoot,
    string RequestKind,
    string OperationName,
    OperationExposure Exposure,
    HttpTransport Transport,
    string NormalizedRoute,
    string DocumentationComment,
    SourceLocationSnapshot? Location,
    GeneratorConfig Configuration)
{
    public HttpTransport? PublicHttp => Exposure == OperationExposure.PublishedInternal ? null : Transport;
}
