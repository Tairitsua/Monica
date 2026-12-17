using System.Security.Cryptography;
using System.Text;
using Monica.Authority.Identity.Abstractions;

namespace Monica.Authority.Identity.Services;

/// <summary>Computes the lowercase hexadecimal digest used by the existing identity store.</summary>
public class PasswordCrypto : IPasswordCrypto
{
    /// <inheritdoc />
    public string? Encrypt(string? password) => Encrypt(password, HashAlgorithmName.MD5);

    /// <inheritdoc />
    public string? Encrypt(string? password, HashAlgorithmName algorithm)
    {
        if (password is null) return null;
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(Encoding.UTF8.GetBytes(password));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
