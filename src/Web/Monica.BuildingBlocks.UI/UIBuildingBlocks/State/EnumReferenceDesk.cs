using System.Globalization;
using Monica.BuildingBlocks.Models;

namespace Monica.BuildingBlocks.UI.UIBuildingBlocks.State;

internal readonly record struct EnumReferenceQuery(string Text, string? Assembly, string? Enum, string? Member)
{
    internal static readonly EnumReferenceQuery Empty = new(string.Empty, null, null, null);
}

internal enum EnumReferencePane { Assemblies, Enums, Values }

internal sealed class EnumReferenceDesk(EnumReferenceSnapshot snapshot)
{
    private EnumReferenceSearch _search = new(snapshot.Assemblies, string.Empty);
    private int _assemblyIndex = -1;
    private int _enumIndex = -1;
    private int _hitIndex = -1;

    internal EnumReferenceSnapshot Snapshot { get; } = snapshot;
    internal IReadOnlyList<EnumReferenceAssembly> Assemblies => Snapshot.Assemblies;
    internal int EnumCount { get; } = snapshot.Assemblies.Sum(static assembly => assembly.Enums.Count);
    internal int MemberCount { get; } = snapshot.Assemblies.Sum(static assembly => assembly.Enums.Sum(static type => type.Members.Count));
    internal EnumReferenceAssembly? LargestAssembly { get; } = snapshot.Assemblies.MaxBy(static assembly => assembly.Enums.Count);

    internal EnumReferenceQuery Query { get; private set; } = EnumReferenceQuery.Empty;
    internal EnumReferencePane Pane { get; set; }
    internal EnumReferenceAssembly? Assembly => _assemblyIndex >= 0 ? Assemblies[_assemblyIndex] : null;
    internal EnumReferenceType? Enum => _enumIndex >= 0 ? Assembly!.Enums[_enumIndex] : null;
    internal IReadOnlyList<string> Terms => _search.Terms;
    internal int MatchCount => _search.Count;
    internal int MatchNumber => _hitIndex + 1;

    internal void Restore(EnumReferenceQuery query)
    {
        SetSearch(query.Text);
        Query = query;
        if (Assemblies.Count == 0)
        {
            return;
        }

        var assemblyIndex = Resolve(Assemblies, query.Assembly, static item => item.Identity, static item => item.Name);
        if (assemblyIndex < 0 && query.Assembly is null && MatchCount > 0)
        {
            SelectHit(0);
            Query = query;
            return;
        }

        var hasAssembly = assemblyIndex >= 0;
        _assemblyIndex = hasAssembly ? assemblyIndex : 0;
        var enums = Assemblies[_assemblyIndex].Enums;
        var enumIndex = Resolve(enums, query.Enum, static item => item.FullName, static item => item.Name);
        _enumIndex = enumIndex >= 0 ? enumIndex : enums.Count == 0 ? -1 : 0;

        var memberIndex = query.Member is { } member && Enum is { } type
            ? FindIndex(type.Members, item => item.Name == member)
            : -1;
        _hitIndex = _search.IndexOf(new EnumReferenceHit(_assemblyIndex, enumIndex, memberIndex));
        if (_hitIndex < 0 && MatchCount > 0)
        {
            _hitIndex = 0;
        }

        Pane = enumIndex >= 0 ? EnumReferencePane.Values : hasAssembly ? EnumReferencePane.Enums : EnumReferencePane.Assemblies;
        if (query.Enum is null && _hitIndex >= 0 && _search[_hitIndex].Assembly == _assemblyIndex)
        {
            Pane = _search[_hitIndex].Pane;
        }
    }

    internal void ChangeSearch(string text)
    {
        if (text == Query.Text)
        {
            return;
        }

        var retainImplicitSelection = Query.Text.Length > 0 && Query.Assembly is null && Assembly is not null;
        SetSearch(text);
        Query = Query with { Text = text, Member = null };
        if (MatchCount > 0)
        {
            SelectHit(0);
        }
        else if (retainImplicitSelection)
        {
            WriteSelection(includeEnum: true);
        }
    }

    internal void SelectAssembly(int index, EnumReferencePane pane = EnumReferencePane.Enums)
    {
        _assemblyIndex = index;
        _enumIndex = Assemblies[index].Enums.Count > 0 ? 0 : -1;
        Pane = pane;
        UpdateCursor(new EnumReferenceHit(index));
        WriteSelection(includeEnum: false);
    }

    internal void SelectLargestAssembly()
    {
        if (LargestAssembly is { } assembly)
        {
            SelectAssembly(FindIndex(Assemblies, candidate => ReferenceEquals(candidate, assembly)), EnumReferencePane.Assemblies);
        }
    }

    internal void SelectEnum(int index)
    {
        _enumIndex = index;
        Pane = EnumReferencePane.Values;
        UpdateCursor(new EnumReferenceHit(_assemblyIndex, index));
        WriteSelection(includeEnum: true);
    }

    internal void Step(bool previous)
    {
        if (MatchCount == 0)
        {
            return;
        }

        var index = (_hitIndex + (previous ? -1 : 1) + MatchCount) % MatchCount;
        SelectHit(index);
    }

    internal int AssemblyHits(int index) => _search.AssemblyCount(index);
    internal int EnumHits(int index) => _search.EnumCount(_assemblyIndex, index);

    internal string AssemblyClass(int index) => RowClass(new EnumReferenceHit(index), _assemblyIndex == index);
    internal string EnumClass(int index) => RowClass(new EnumReferenceHit(_assemblyIndex, index), _enumIndex == index);
    internal string MemberClass(int index) => RowClass(new EnumReferenceHit(_assemblyIndex, _enumIndex, index));

    internal bool AssemblySelected(int index) => _assemblyIndex == index;
    internal bool EnumSelected(int index) => _enumIndex == index;
    internal bool CurrentAssembly(int index) => IsCurrent(new EnumReferenceHit(index));
    internal bool CurrentEnum(int index) => IsCurrent(new EnumReferenceHit(_assemblyIndex, index));
    internal bool CurrentMember(int index) => IsCurrent(new EnumReferenceHit(_assemblyIndex, _enumIndex, index));

    private void SetSearch(string text)
    {
        if (text != Query.Text)
        {
            _search = new EnumReferenceSearch(Assemblies, text);
            _hitIndex = -1;
        }
    }

    private void SelectHit(int index)
    {
        _hitIndex = index;
        var hit = _search[index];
        _assemblyIndex = hit.Assembly;
        _enumIndex = hit.Enum >= 0 ? hit.Enum : Assembly!.Enums.Count > 0 ? 0 : -1;
        Pane = hit.Pane;
        WriteSelection(includeEnum: hit.Enum >= 0, member: hit.Member >= 0 ? Enum!.Members[hit.Member].Name : null);
    }

    private void UpdateCursor(EnumReferenceHit hit)
    {
        var index = _search.IndexOf(hit);
        if (index >= 0)
        {
            _hitIndex = index;
        }
    }

    private void WriteSelection(bool includeEnum, string? member = null)
    {
        var assembly = Assembly!;
        var assemblyKey = Assemblies.Count(candidate => candidate.Name == assembly.Name) == 1
            ? assembly.Name
            : assembly.Identity;
        var enumKey = includeEnum && Enum is { } type
            ? assembly.Enums.Count(candidate => candidate.Name == type.Name) == 1 ? type.Name : type.FullName
            : null;
        Query = Query with { Assembly = assemblyKey, Enum = enumKey, Member = member };
    }

    private bool IsCurrent(EnumReferenceHit hit) => _hitIndex >= 0 && _search[_hitIndex] == hit;

    private string RowClass(EnumReferenceHit hit, bool selected = false)
    {
        var matched = _search.IndexOf(hit) >= 0;
        return $"{(selected ? " is-selected" : string.Empty)}{(matched ? " is-match" : string.Empty)}{(IsCurrent(hit) ? " is-current" : string.Empty)}";
    }

    private static int Resolve<T>(IReadOnlyList<T> items, string? key, Func<T, string> id, Func<T, string> shortName)
    {
        if (string.IsNullOrEmpty(key))
        {
            return -1;
        }

        var exact = FindIndex(items, item => id(item) == key);
        return exact >= 0 ? exact : FindIndex(items, item => shortName(item) == key);
    }

    private static int FindIndex<T>(IReadOnlyList<T> items, Func<T, bool> matches)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (matches(items[i]))
            {
                return i;
            }
        }
        return -1;
    }

    internal static (string? Text, bool MissingTranslation) GetDescription(EnumReferenceMember member, CultureInfo culture)
    {
        for (var language = culture; !string.IsNullOrEmpty(language.Name); language = language.Parent)
        {
            if (member.LocalizedDescriptions.TryGetValue(language.Name, out var localized))
            {
                return (localized, false);
            }
        }

        var description = member.Description;
        if (string.IsNullOrWhiteSpace(description))
        {
            return (null, member.LocalizedDescriptions.Count > 0);
        }

        if (culture.TwoLetterISOLanguageName == "en" && ContainsHan(description))
        {
            return (null, true);
        }

        return (description, false);
    }

    private static bool ContainsHan(string text)
    {
        // An unlabelled legacy description with Han characters is still available in Chinese.
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= 0x3400 and <= 0x4DBF
                or >= 0x4E00 and <= 0x9FFF
                or >= 0xF900 and <= 0xFAFF
                or >= 0x20000 and <= 0x323AF)
            {
                return true;
            }
        }
        return false;
    }
}
