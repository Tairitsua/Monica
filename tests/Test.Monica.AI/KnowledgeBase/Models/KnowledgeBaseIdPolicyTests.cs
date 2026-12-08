using Monica.AI.KnowledgeBase.Models;

namespace Test.Monica.AI.KnowledgeBase.Models;

public sealed class KnowledgeBaseIdPolicyTests
{
    [Theory]
    [InlineData("  Orders-9 ", "orders-9")]
    [InlineData("CON", "con")]
    [InlineData("base", "base")]
    public void RequireValid_WhenIdIsValid_ShouldReturnCanonicalId(string id, string canonical)
        => Assert.Equal(canonical, KnowledgeBaseIdPolicy.RequireValid(id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("-base")]
    [InlineData("base-")]
    [InlineData("two--words")]
    [InlineData("two_words")]
    [InlineData("two words")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a\0b")]
    [InlineData("\u77e5\u8bc6")]
    public void RequireValid_WhenIdIsInvalid_ShouldReject(string? id)
    {
        var error = Assert.Throws<ArgumentException>(() => KnowledgeBaseIdPolicy.RequireValid(id, "id"));
        Assert.Equal("id", error.ParamName);
    }

    [Fact]
    public void RequireValid_WhenIdExceedsMaximumLength_ShouldReject()
    {
        var maxId = new string('a', KnowledgeBaseIdPolicy.MaxLength);
        Assert.Equal(maxId, KnowledgeBaseIdPolicy.RequireValid(maxId));
        Assert.Throws<ArgumentException>(() => KnowledgeBaseIdPolicy.RequireValid(maxId + "a"));
    }
}
