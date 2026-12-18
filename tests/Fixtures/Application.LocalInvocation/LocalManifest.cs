using ApplicationModel.Domain;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;

namespace Test.Monica.Application;

internal static class LocalTestComposition
{
    internal static void AddTestingOperations<TManifest>(this IMonicaBuilder builder) where TManifest : LocalManifest
    {
        builder.ConfigureApplication(options => options.AppId = "local");
        builder.AddApplicationModel(options =>
        {
            options.ManifestType = typeof(TManifest);
            options.Applications = new Dictionary<string, ApplicationPlacement> { ["local"] = new() { Roles = ["testing"] } };
        });
        builder.AddApplicationInvocation();
    }
}

public abstract class LocalManifest(params string[] methods) : IApplicationManifest
{
    private readonly OperationCatalog _catalog = OperationCatalog.FromAssemblies([typeof(LocalManifest).Assembly]);
    public IReadOnlyList<ApplicationDomainDefinition> Domains => [new("Ordering", typeof(DomainDeclaration).Assembly.GetName().Name!)];
    public IReadOnlyList<ApplicationRoleDefinition> Roles => [new("testing", "Ordering", typeof(LocalManifest).Assembly.GetName().Name!)];
    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        _catalog.Operations.Where(op => methods.Contains(op.MethodName)).ToArray();
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients =>
        _catalog.ApiClients.Where(c => Operations.Any(op => op.ContractMethod?.DeclaringType == c.InterfaceType)).ToArray();
}

public sealed class IdentityManifest() : LocalManifest("StoreAsync", "IdentityAsync");
public sealed class TransactionManifest() : LocalManifest("CoordinateAsync", "TransactionChildAsync", "TransactionScopeAsync", "ReadTransactionAsync", "ConsistentReadAsync");
public sealed class ProbeManifest() : LocalManifest("QueryGetAsync", "CommandGetAsync", "PostAsync", "OverrideAsync");
