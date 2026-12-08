using System.Globalization;
using Monica.BuildingBlocks.Models;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.State;

internal readonly record struct EnumReferenceHit(int Assembly, int Enum = -1, int Member = -1)
{
    internal EnumReferencePane Pane => Member >= 0 ? EnumReferencePane.Values
        : Enum >= 0 ? EnumReferencePane.Enums
        : EnumReferencePane.Assemblies;
}

internal sealed class EnumReferenceSearch
{
    private readonly List<EnumReferenceHit> _hits = [];
    private readonly Dictionary<EnumReferenceHit, int> _indices = [];
    private readonly Dictionary<int, int> _assemblyCounts = [];
    private readonly Dictionary<(int Assembly, int Enum), int> _enumCounts = [];

    internal EnumReferenceSearch(IReadOnlyList<EnumReferenceAssembly> assemblies, string query)
    {
        Terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (Terms.Count == 0)
        {
            return;
        }

        for (var ai = 0; ai < assemblies.Count; ai++)
        {
            var group = assemblies[ai];
            if (Matches(group.Identity))
            {
                Add(new EnumReferenceHit(ai));
            }

            for (var ei = 0; ei < group.Enums.Count; ei++)
            {
                var type = group.Enums[ei];
                if (Matches(type.Name))
                {
                    Add(new EnumReferenceHit(ai, ei));
                }

                for (var mi = 0; mi < type.Members.Count; mi++)
                {
                    var member = type.Members[mi];
                    var searchable = string.Join(' ', new string?[]
                    {
                        member.Position.ToString(CultureInfo.InvariantCulture), member.Name, member.Description
                    }.Concat(member.LocalizedDescriptions.Values));
                    if (Matches(searchable))
                    {
                        Add(new EnumReferenceHit(ai, ei, mi));
                    }
                }
            }
        }
    }

    internal IReadOnlyList<string> Terms { get; }
    internal int Count => _hits.Count;
    internal EnumReferenceHit this[int index] => _hits[index];
    internal int IndexOf(EnumReferenceHit hit) => _indices.GetValueOrDefault(hit, -1);
    internal int AssemblyCount(int index) => _assemblyCounts.GetValueOrDefault(index);
    internal int EnumCount(int assembly, int type) => _enumCounts.GetValueOrDefault((assembly, type));

    private bool Matches(string text) => Terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));

    private void Add(EnumReferenceHit hit)
    {
        _indices.Add(hit, _hits.Count);
        _hits.Add(hit);
        _assemblyCounts[hit.Assembly] = AssemblyCount(hit.Assembly) + 1;
        if (hit.Enum >= 0)
        {
            _enumCounts[(hit.Assembly, hit.Enum)] = EnumCount(hit.Assembly, hit.Enum) + 1;
        }
    }
}
