using Monica.EventBus.Annotations;
using Xunit;

namespace Test.Monica.EventBus.Services;

public sealed class EventNameTests
{
    [Fact]
    public void Resolve_WhenProviderIsPresent_ShouldUseItsNameIncludingInheritedAndCustomProviders()
    {
        Assert.Equal("order.saved", EventNameAttribute.GetNameOrDefault<Saved>());
        Assert.Equal("order.saved", EventNameAttribute.GetNameOrDefault(typeof(Derived)));
        Assert.Equal("custom.Payload", EventNameAttribute.GetNameOrDefault<Payload>());
    }

    [Fact]
    public void Resolve_WhenNoProviderIsPresent_ShouldKeepFullClrName()
    {
        Assert.Equal(typeof(Plain).FullName, EventNameAttribute.GetNameOrDefault<Plain>());
        Assert.Equal(typeof(Plain).FullName + ".created", EventNameAttribute.GetNameOrDefault<Created<Plain>>());
    }

    [Fact]
    public void Resolve_WhenPayloadAlsoHasAProvider_ShouldComposeEachLevel()
    {
        Assert.Equal("fips.entity.order.saved.v1", EventNameAttribute.GetNameOrDefault<Change<Saved>>());
        Assert.Equal("fips.entity.custom.Payload.created.v1", EventNameAttribute.GetNameOrDefault<Change<Created<Payload>>>());
    }

    [Theory]
    [InlineData(typeof(Invalid))]
    [InlineData(typeof(Pair<int, string>))]
    public void Resolve_WhenArityIsInvalid_ShouldRejectTheEventType(Type type)
    {
        var error = Assert.Throws<ArgumentException>(() => EventNameAttribute.GetNameOrDefault(type));
        Assert.Equal("eventType", error.ParamName);
    }

    [EventName("order.saved")] private class Saved;
    private sealed class Derived : Saved;
    private sealed class Plain;
    [CustomName] private sealed class Payload;
    [GenericEventName(Prefix = "fips.entity.", Postfix = ".v1")] private sealed class Change<T>;
    [GenericEventName(Postfix = ".created")] private sealed class Created<T>;
    [GenericEventName] private sealed class Invalid;
    [GenericEventName] private sealed class Pair<T, TOther>;

    private sealed class CustomNameAttribute : Attribute, IEventNameProvider
    {
        public string GetName(Type eventType) => "custom." + eventType.Name;
    }
}
