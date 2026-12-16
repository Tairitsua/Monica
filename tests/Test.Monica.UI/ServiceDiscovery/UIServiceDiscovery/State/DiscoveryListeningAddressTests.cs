using AwesomeAssertions;
using Monica.ServiceDiscovery.UI.UIServiceDiscovery.State;
using Xunit;

namespace Test.Monica.ServiceDiscovery.UI.UIServiceDiscovery.State;

public sealed class DiscoveryListeningAddressTests
{
    [Fact]
    public void Roster_and_details_share_the_same_supported_address_rules()
    {
        var metadata = new Dictionary<string, string>
        {
            ["LISTENING_ADDRESS"] = "https://sample.invalid:8443; http://localhost:0, https://ignored@sample.invalid",
            ["k8s_listening_addresses"] = "ftp://ignored.invalid, http://[::1]:8080, /relative",
            ["BUILD_ADDRESS"] = "R2"
        };

        DiscoveryListeningAddresses.Read(metadata).Select(uri => uri.AbsoluteUri)
            .Should().Equal("https://sample.invalid:8443/", "http://[::1]:8080/");
        DiscoveryListeningAddresses.Summary(metadata, hidden: false)
            .Should().Be("https://sample.invalid:8443/; http://[::1]:8080/");
        DiscoveryListeningAddresses.VisibleMetadata(metadata, hidden: false).ToDictionary()
            .Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["LISTENING_ADDRESS"] = "https://sample.invalid:8443/",
                ["k8s_listening_addresses"] = "http://[::1]:8080/",
                ["BUILD_ADDRESS"] = "R2"
            });
    }

    [Fact]
    public void Hiding_reserved_keys_preserves_unrelated_metadata_and_the_original_snapshot()
    {
        var metadata = new Dictionary<string, string>
        {
            ["listening_address"] = "https://first.invalid",
            ["K8S_LISTENING_ADDRESSES"] = "https://second.invalid",
            ["LISTENING_ADDRESS_NOTE"] = "custom note",
            ["zone"] = "north"
        };

        DiscoveryListeningAddresses.Summary(metadata, hidden: true).Should().BeNull();
        DiscoveryListeningAddresses.VisibleMetadata(metadata, hidden: true).ToDictionary()
            .Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["LISTENING_ADDRESS_NOTE"] = "custom note",
                ["zone"] = "north"
            });
        metadata.Should().HaveCount(4);
        metadata["listening_address"].Should().Be("https://first.invalid");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ;, ")]
    [InlineData("https://ignored@sample.invalid, file:///discarded")]
    public void Empty_or_unsupported_values_have_no_summary_or_copy_target(string value)
    {
        var metadata = new Dictionary<string, string> { ["LISTENING_ADDRESS"] = value };

        DiscoveryListeningAddresses.Read(metadata).Should().BeEmpty();
        DiscoveryListeningAddresses.Summary(metadata, hidden: false).Should().BeNull();
        DiscoveryListeningAddresses.VisibleMetadata(metadata, hidden: false).Should().BeEmpty();
    }
}
