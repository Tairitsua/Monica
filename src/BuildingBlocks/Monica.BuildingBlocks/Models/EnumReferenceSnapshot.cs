namespace Monica.BuildingBlocks.Models;

/// <summary>The complete public enum reference captured from the current host's discovery scope.</summary>
/// <param name="Service">The host publishing the metadata.</param>
/// <param name="CapturedAt">The UTC time when the query completed.</param>
/// <param name="Assemblies">The discovered assemblies containing public enums.</param>
public sealed record EnumReferenceSnapshot(
    BuildingBlockServiceIdentity Service,
    DateTimeOffset CapturedAt,
    IReadOnlyList<EnumReferenceAssembly> Assemblies);

/// <summary>Public enums from one discovered assembly.</summary>
/// <param name="Identity">The full CLR assembly identity, including version, culture, and public key token.</param>
/// <param name="Name">The short assembly name.</param>
/// <param name="Version">The assembly version, when declared.</param>
/// <param name="Enums">The public enum types within the assembly.</param>
public sealed record EnumReferenceAssembly(
    string Identity,
    string Name,
    string? Version,
    IReadOnlyList<EnumReferenceType> Enums);

/// <summary>One public CLR enum and its declared members.</summary>
/// <param name="FullName">The CLR full type name, unique within the assembly.</param>
/// <param name="Name">The short type name.</param>
/// <param name="Members">The declared fields in metadata order, including separately named aliases.</param>
public sealed record EnumReferenceType(string FullName, string Name, IReadOnlyList<EnumReferenceMember> Members);

/// <summary>A named enum constant with its declared documentation.</summary>
/// <param name="Position">The zero-based position in CLR declaration order, independent of the numeric constant.</param>
/// <param name="Name">The member's declared field name.</param>
/// <param name="Description">The invariant description declared with <see cref="System.ComponentModel.DescriptionAttribute"/>, if any.</param>
/// <param name="LocalizedDescriptions">Descriptions keyed by culture name, independent of the capture's request culture.</param>
public sealed record EnumReferenceMember(
    int Position,
    string Name,
    string? Description,
    IReadOnlyDictionary<string, string> LocalizedDescriptions);
