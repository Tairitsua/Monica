using AwesomeAssertions;
using Monica.AI.Mcp.Models;
using Monica.Modules;

namespace Test.Monica.AI.Modules;

public sealed class ModuleMcpTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateOptions_WhenPolicyIsBlank_ShouldReject(string policy)
    {
        var options = new ModuleMcpOption { McpHttpAuthorizationPolicy = policy };

        Action validate = () => new ModuleMcp().ValidateOptions(options, null);

        validate.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ValidateOptions_WhenAnonymousAccessHasNamedPolicy_ShouldReject()
    {
        var options = new ModuleMcpOption
        {
            HttpAuthorizationMode = McpHttpAuthorizationMode.AllowAnonymous,
            McpHttpAuthorizationPolicy = "McpClients"
        };

        Action validate = () => new ModuleMcp().ValidateOptions(options, null);

        validate.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ValidateOptions_WhenPolicyIsAssignedDirectly_ShouldRequireAuthorization()
    {
        var options = new ModuleMcpOption { McpHttpAuthorizationPolicy = " McpClients " };

        new ModuleMcp().ValidateOptions(options, null);

        options.HttpAuthorizationMode.Should().Be(McpHttpAuthorizationMode.RequireAuthorization);
        options.McpHttpAuthorizationPolicy.Should().Be("McpClients");
    }

    [Theory]
    [InlineData("/mcp", "workflow", "/mcp/workflow")]
    [InlineData("tools/mcp/", "server with spaces", "/tools/mcp/server%20with%20spaces")]
    [InlineData("/", "workflow", "/workflow")]
    public void CreateHttpEndpointPath_ShouldUseTheFrameworkEndpointProjection(
        string basePath,
        string serverName,
        string expected)
    {
        var options = new ModuleMcpOption
        {
            McpHttpEndpointPath = basePath
        };

        options.CreateHttpEndpointPath(serverName).Should().Be(expected);
    }
}
