using Monica.Core.Localization;
using System.ComponentModel;
using System.Reflection;
using Monica.BuildingBlocks.Abstractions;
using Monica.BuildingBlocks.Annotations;
using Monica.BuildingBlocks.Models;

namespace Monica.BuildingBlocks.Services;

internal sealed class BuildingBlockCatalogService(
    IBuildingBlockCatalog catalog,
    BuildingBlockProjectionService projections)
{
    internal List<BuildingBlockSummary> GetAll()
    {
        return projections.GetAll();
    }

    internal BuildingBlockDashboardSnapshot GetDashboard()
    {
        return projections.GetDashboard();
    }

    internal Task<BuildingBlockDetail> GetDetailAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        return projections.GetDetailAsync(key, cancellationToken);
    }

    internal List<BuildingBlockDomainEventInfo> GetDomainEvents()
    {
        return projections.GetDomainEvents();
    }

    internal EnumReferenceSnapshot GetEnumReference(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assemblies = catalog.PublicEnumTypes
            .GroupBy(static type => type.Assembly)
            .Select(group =>
            {
                var identity = group.Key.GetName();
                var enums = group.OrderBy(static type => type.Name, StringComparer.Ordinal)
                    .ThenBy(static type => type.FullName, StringComparer.Ordinal)
                    .Select(type => ReadEnumReference(type, cancellationToken))
                    .ToArray();
                return new EnumReferenceAssembly(identity.FullName, identity.Name!, identity.Version?.ToString(), enums);
            })
            .OrderBy(static assembly => assembly.Name, StringComparer.Ordinal)
            .ThenBy(static assembly => assembly.Identity, StringComparer.Ordinal)
            .ToArray();
        return new EnumReferenceSnapshot(projections.CreateServiceIdentity(), DateTimeOffset.UtcNow, assemblies);
    }

    private static EnumReferenceType ReadEnumReference(Type type, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var members = type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static field => field.IsLiteral)
            .OrderBy(static field => field.MetadataToken)
            .Select(ReadEnumMember)
            .ToArray();
        return new EnumReferenceType(type.FullName!, type.Name, members);
    }

    private static EnumReferenceMember ReadEnumMember(FieldInfo field, int position)
    {
        string? description = null;
        var localized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in field.CustomAttributes)
        {
            if (attribute.AttributeType == typeof(DescriptionAttribute) && attribute.ConstructorArguments.Count == 1)
            {
                description = attribute.ConstructorArguments[0].Value as string;
            }
            else if (attribute.AttributeType == typeof(EnumMemberDescriptionAttribute)
                     && attribute.ConstructorArguments[0].Value is string culture
                     && attribute.ConstructorArguments[1].Value is string text
                     && !string.IsNullOrWhiteSpace(culture) && !string.IsNullOrWhiteSpace(text))
            {
                localized.TryAdd(culture, text);
            }
        }

        return new EnumReferenceMember(position, field.Name, description, localized);
    }

    internal List<DtoAssemblyEnumInfo> GetEnumInfo(string? name = null)
    {
        if (name == null)
        {
            return catalog.EnumTypes
                .GroupBy(item => item.Value.Assembly.FullName)
                .Select(group => new DtoAssemblyEnumInfo
                {
                    From = group.Key,
                    Enums = group.Select(item => new DtoEnumInfo
                    {
                        Name = item.Key,
                        Values = item.Value.GetEnumValues().OfType<Enum>().Select((value, index) => new DtoEnumValue
                        {
                            Index = index,
                            Name = value.ToString(),
                            Description = value.GetDescription(),
                        }).ToList()
                    }).ToList()
                })
                .ToList();
        }

        if (!catalog.EnumTypes.TryGetValue(name, out var enumType))
        {
            throw new KeyNotFoundException($"Enum type '{name}' was not found in the current host's building-block catalog.");
        }

        return
        [
            new DtoAssemblyEnumInfo
            {
                From = enumType.Assembly.FullName,
                Enums =
                [
                    new DtoEnumInfo
                    {
                        Name = name,
                        Values = enumType.GetEnumValues().OfType<Enum>().Select((value, index) => new DtoEnumValue
                        {
                            Index = index,
                            Name = value.ToString(),
                            Description = value.GetDescription(),
                        }).ToList()
                    }
                ]
            }
        ];
    }
}
