using System.Security.Cryptography;
using Monica.Tool.Security;

namespace Test.Monica.Tool.Security;

public sealed class SecurityContractTests
{
    [Theory]
    [InlineData("abc", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("", "d41d8cd98f00b204e9800998ecf8427e")]
    public void ComputeHex_WhenUsingDefaultAlgorithm_ShouldReturnMd5(string input, string expected)
    {
        Hashing.ComputeHex(input).Should().Be(expected);
    }

    [Fact]
    public void ComputeHex_WhenUsingSha256AndUppercase_ShouldReturnExpectedText()
    {
        Hashing.ComputeHex("abc", HashAlgorithmName.SHA256, lowercase: false)
            .Should().Be("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
    }
}
