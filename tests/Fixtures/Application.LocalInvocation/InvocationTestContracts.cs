using System.ComponentModel.DataAnnotations;
namespace Test.Monica.Application.PublishedLanguages.DomainTesting.Requests;

/// <summary>Stores one entry through the same local or HTTP application contract.</summary>
public sealed class CommandStore
{
    public CommandStore() { }
    public CommandStore(string name, bool Fail = false) { Name = name; this.Fail = Fail; }
    [Required]
    public string Name { get; set; } = "";
    public bool Fail { get; set; }
    public bool CallNested { get; set; }
}

/// <summary>Reads the current caller and scope with transport-independent query semantics.</summary>
public sealed record QueryIdentity(bool WaitForPeer = false);

public sealed record OperationReceipt(Guid ScopeId, string? User, Guid NestedScopeId = default);
