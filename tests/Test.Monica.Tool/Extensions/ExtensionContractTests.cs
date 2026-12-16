using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Monica.Tool.Extensions;

namespace Test.Monica.Tool.Extensions;

public sealed class ExtensionContractTests
{
    [Theory]
    [InlineData("URLValue", "urlValue")]
    [InlineData("API2Response", "api2Response")]
    [InlineData("API_Key", "api_Key")]
    [InlineData("API", "api")]
    [InlineData("OrderV2Item", "orderV2Item")]
    [InlineData("A", "a")]
    [InlineData("alreadyCamel", "alreadyCamel")]
    [InlineData("", "")]
    public void ToCamelCase_ShouldPreserveExistingFieldNames(string name, string expected)
    {
        name.ToCamelCase().Should().Be(expected);
    }

    [Fact]
    public void ReplaceFirst_ShouldLeaveSubsequentMatchesAndUnmatchedTextIntact()
    {
        "A-B-a".ReplaceFirst("a", "new", StringComparison.OrdinalIgnoreCase).Should().Be("new-B-a");
        "A-B-a".ReplaceFirst("c", "").Should().Be("A-B-a");
        "A-B-a".Right(3).Should().Be("B-a");
    }

    [Fact]
    public void CollectionOperations_ShouldRespectTheComparerAndSkipDisabledFilters()
    {
        ICollection<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        keys.AddIfNotContains("A").Should().BeFalse();
        keys.AddIfNotContains("B").Should().BeTrue();
        keys.WhereIf(false, _ => throw new InvalidOperationException()).Should().BeSameAs(keys);
        keys.WhereIf(true, x => x == "B").Should().Equal("B");
    }

    [Fact]
    public void RuntimeLookup_PrefersTheMostSpecificPublicProperty()
    {
        var model = new DerivedResult();
        model.GetPropertyValue(nameof(DerivedResult.Value)).Should().Be(2);
        model.GetPropertyValue("Missing").Should().BeNull();
    }

    [Fact]
    public void TypeChecks_ShouldRecognizeClosedInterfacesAndNumericValuesWithoutTreatingEnumsAsNumbers()
    {
        typeof(IEnumerable<int>).IsImplementInterfaceGeneric(typeof(IEnumerable<>), out var contract).Should().BeTrue();
        contract.Should().Be(typeof(IEnumerable<int>));
        typeof(List<string>).IsImplementInterfaceGeneric(typeof(IEnumerable<>), out contract).Should().BeTrue();
        contract.Should().Be(typeof(IEnumerable<string>));
        typeof(decimal?).IsNumeric().Should().BeTrue();
        typeof(DayOfWeek?).IsNumeric().Should().BeFalse();
    }

    private class BaseResult
    {
        public string Value => "base";
    }

    private sealed class DerivedResult : BaseResult
    {
        public new int Value => 2;
    }

    [Fact]
    public void ConvertToString_WhenReadingText_ShouldStartAtCurrentPositionAndLeaveStreamOpen()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("Monica"));
        stream.Position = 3;

        stream.ConvertToString().Should().Be("ica");
        stream.CanRead.Should().BeTrue();
    }

    [Fact]
    public void EnumerableHelpers_WhenSourceIsSingleUse_ShouldEnumerateOnlyOnce()
    {
        var source = new SingleUseEnumerable<KeyValuePair<int, string?>>(
            [new(1, null), new(2, "value")]);

        source.TryGetKey(null, out var key).Should().BeTrue();
        key.Should().Be(1);
    }

    [Fact]
    public void IsNullOrEmptySet_WhenEnumeratorIsDisposable_ShouldDisposeIt()
    {
        var source = new DisposableEnumerable();

        ((IEnumerable)source).IsNullOrEmptySet().Should().BeFalse();
        source.WasDisposed.Should().BeTrue();
    }

    [Fact]
    public void TakeTuple_WhenSourceIsUnbounded_ShouldStopAtLastRequestedIndex()
    {
        var result = Infinite().TakeTuple(2, 4);

        result.Should().Be((2, 4));
    }

    [Fact]
    public void TimeHelpers_WhenFindingNextBoundaries_ShouldReturnPositiveAccurateSpans()
    {
        var value = new DateTime(2026, 8, 13, 10, 15, 30, 500, DateTimeKind.Utc);

        value.NextMinuteSpan().Should().Be(TimeSpan.FromSeconds(29.5));
        value.NextHourSpan().Should().Be(TimeSpan.FromMinutes(44) + TimeSpan.FromSeconds(29.5));
        value.NextDaySpan().Should().Be(TimeSpan.FromHours(13) + TimeSpan.FromMinutes(44) + TimeSpan.FromSeconds(29.5));
        TimeExtensions.Truncate(value, TimeExtensions.DateTimePart.Year)
            .Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        TimeExtensions.Truncate(value, TimeExtensions.DateTimePart.Month)
            .Should().Be(new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void EnumFlags_WhenUnderlyingTypeIsUnsignedLong_ShouldPreserveHighBits()
    {
        var combined = LargeFlags.Low.Add(LargeFlags.High);

        combined.Should().Be(LargeFlags.Low | LargeFlags.High);
        combined.Remove(LargeFlags.Low).Should().Be(LargeFlags.High);
        "Low,High".RetrieveFlags<LargeFlags>(',').Should().Be(combined);
    }

    [Fact]
    public void AttributeCache_WhenAttributeIsMissing_ShouldCacheNegativeLookupSafely()
    {
        typeof(AttributeModel).GetCustomAttributeCached<DescriptionAttribute>().Should().BeNull();
        typeof(AttributeModel).GetCustomAttributeCached<DescriptionAttribute>().Should().BeNull();
        typeof(AttributeModel).GetCustomAttributeCached<DescriptionAttribute, AttributeModel, object>(
            model => model.Value).Should().BeNull();
    }

    [Fact]
    public void AttributeCache_WhenSourceTypeIsCollectible_ShouldNotRootItsAssembly()
    {
        var weakType = CacheCollectibleType();

        for (var attempt = 0; attempt < 10 && weakType.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        weakType.IsAlive.Should().BeFalse();
    }

    [Fact]
    public void StringHelpers_WhenCharactersAreRegexMetacharacters_ShouldTreatThemLiterally()
    {
        "a]b-c^d\\e".FilterChars(']', '-', '^', '\\').Should().Be("abcde");
        "ab".Repeat(3).Should().Be("ababab");
        "abc".AllIndexOf(string.Empty).Should().BeEmpty();
    }

    private static IEnumerable<int> Infinite()
    {
        for (var value = 0;; value++) yield return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CacheCollectibleType()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName($"Monica.Tool.Tests.Collectible.{Guid.NewGuid():N}"),
            AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Main");
        var type = module.DefineType("CollectibleModel").CreateType()!;
        type.GetCustomAttributeCached<DescriptionAttribute>().Should().BeNull();
        return new WeakReference(type);
    }

    [Flags]
    private enum LargeFlags : ulong
    {
        Low = 1,
        High = 1UL << 63
    }

    private sealed class AttributeModel
    {
        public string Value { get; set; } = string.Empty;
    }

    private sealed class SingleUseEnumerable<T>(IEnumerable<T> values) : IEnumerable<T>
    {
        private bool _enumerated;

        public IEnumerator<T> GetEnumerator()
        {
            if (_enumerated) throw new InvalidOperationException("The source was enumerated more than once.");
            _enumerated = true;
            return values.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class DisposableEnumerable : IEnumerable
    {
        public bool WasDisposed { get; private set; }

        public IEnumerator GetEnumerator() => new Enumerator(this);

        private sealed class Enumerator(DisposableEnumerable owner) : IEnumerator, IDisposable
        {
            private bool _moved;
            public object Current => 1;

            public bool MoveNext()
            {
                if (_moved) return false;
                _moved = true;
                return true;
            }

            public void Reset() => _moved = false;
            public void Dispose() => owner.WasDisposed = true;
        }
    }
}
