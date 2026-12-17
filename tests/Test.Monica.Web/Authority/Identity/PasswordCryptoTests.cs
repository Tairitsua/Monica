using System.Security.Cryptography;
using Monica.Authority.Identity.Services;
using Xunit;

namespace Test.Monica.Authority.Identity;

public sealed class PasswordCryptoTests
{
    [Theory]
    [InlineData("abc", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("", "d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData(null, null)]
    public void Encrypt_ShouldPreserveStoredDigests(string? input, string? expected)
    {
        Assert.Equal(expected, new PasswordCrypto().Encrypt(input));
    }

    [Fact]
    public void Encrypt_WithExplicitAlgorithm_ShouldProduceLowercaseHex()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            new PasswordCrypto().Encrypt("abc", HashAlgorithmName.SHA256));
    }
}
