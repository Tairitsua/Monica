using Monica.WebApi.ModelQuery.Models;
using Monica.WebApi.ModelQuery.Services;
using Xunit;

namespace Test.Monica.WebApi.ModelQuery.Services;

public sealed class RuntimeProjectionTypeFactoryTests
{
    [Fact]
    public void GetOrCreateType_WhenSignaturesAreEqual_ShouldReuseAnOrderedPublicType()
    {
        RuntimeProjectionProperty[] properties = [new("Label", typeof(string)), new("Count", typeof(int))];
        var type = RuntimeProjectionTypeFactory.GetOrCreateType(properties);
        properties[0] = new("Changed", typeof(string));

        Assert.Same(type, RuntimeProjectionTypeFactory.GetOrCreateType([new("Label", typeof(string)), new("Count", typeof(int))]));
        Assert.NotSame(type, RuntimeProjectionTypeFactory.GetOrCreateType(properties));
        Assert.NotSame(type, RuntimeProjectionTypeFactory.GetOrCreateType([new("Count", typeof(int)), new("Label", typeof(string))]));
        Assert.NotSame(type, RuntimeProjectionTypeFactory.GetOrCreateType([new("Label", typeof(string)), new("Count", typeof(long))]));
        Assert.NotSame(type, RuntimeProjectionTypeFactory.GetOrCreateType([new("label", typeof(string)), new("Count", typeof(int))]));
        Assert.True(type.IsPublic && type.IsSealed && type.IsClass);
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
        Assert.Equal(new[] { ("Label", typeof(string)), ("Count", typeof(int)) },
            type.GetProperties().Select(property => (property.Name, property.PropertyType)));
        Assert.All(type.GetProperties(), property => Assert.True(property.CanRead && property.CanWrite));
    }

    [Fact]
    public void GetOrCreateType_WhenInstancesHoldTheSameValues_ShouldCompareAndHashByValue()
    {
        RuntimeProjectionProperty[] properties = [new("Name", typeof(string)), new("Count", typeof(int)), new("Score", typeof(int?)), new("Tag", typeof(object))];
        var type = RuntimeProjectionTypeFactory.GetOrCreateType(properties);
        var left = Activator.CreateInstance(type)!;
        var right = Activator.CreateInstance(type)!;

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.True(left.Equals(left));
        Assert.False(left.Equals(null));

        foreach (var row in new[] { left, right })
        {
            type.GetProperty("Name")!.SetValue(row, "same");
            type.GetProperty("Count")!.SetValue(row, 7);
            type.GetProperty("Score")!.SetValue(row, 42);
            type.GetProperty("Tag")!.SetValue(row, 10);
        }
        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.Single(new[] { left, right }.Distinct());

        type.GetProperty("Score")!.SetValue(right, null);
        Assert.NotEqual(left, right);
        var reordered = RuntimeProjectionTypeFactory.GetOrCreateType(properties.Reverse().ToArray());
        var other = Activator.CreateInstance(reordered)!;
        foreach (var property in properties)
            reordered.GetProperty(property.Name)!.SetValue(other, type.GetProperty(property.Name)!.GetValue(left));
        Assert.NotEqual(left, other);
    }

    [Fact]
    public void GetOrCreateType_WhenCalledConcurrently_ShouldPublishOnlyOneTypePerSignature()
    {
        var types = new Type[32];
        Parallel.For(0, types.Length, index =>
        {
            types[index] = RuntimeProjectionTypeFactory.GetOrCreateType([new($"Group{index % 2}", typeof(int))]);
        });

        Assert.NotSame(types[0], types[1]);
        Assert.Same(types[0].Assembly, types[1].Assembly);
        for (var index = 0; index < types.Length; index++) Assert.Same(types[index % 2], types[index]);
    }

    [Fact]
    public void GetOrCreateType_WhenSignatureIsInvalid_ShouldRejectItBeforeEmission()
    {
        Assert.Throws<ArgumentNullException>(() => RuntimeProjectionTypeFactory.GetOrCreateType(null!));
        Assert.Throws<ArgumentException>(() => RuntimeProjectionTypeFactory.GetOrCreateType([]));
        Assert.Throws<ArgumentException>(() => RuntimeProjectionTypeFactory.GetOrCreateType([new(" ", typeof(int))]));
        Assert.Throws<ArgumentException>(() => RuntimeProjectionTypeFactory.GetOrCreateType([new("Value", null!)]));
        Assert.Throws<ArgumentException>(() => RuntimeProjectionTypeFactory.GetOrCreateType([new("Value", typeof(int)), new("Value", typeof(string))]));
    }
}
