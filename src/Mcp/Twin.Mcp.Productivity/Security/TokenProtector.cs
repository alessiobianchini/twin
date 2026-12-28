using System.Security.Cryptography;

namespace Twin.Mcp.Productivity.Security;

/// <summary>
/// Encrypts OAuth token caches at rest with AES-256-GCM (ADR-0001, Security). Layout: nonce | tag | ciphertext.
/// </summary>
public sealed class TokenProtector
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    /// <param name="base64Key">32 random bytes, base64-encoded.</param>
    public TokenProtector(string base64Key)
    {
        var key = new byte[KeySize];
        if (!Convert.TryFromBase64String(base64Key, key, out var written) || written != KeySize)
        {
            throw new ArgumentException("The token encryption key must be 32 bytes, base64-encoded.", nameof(base64Key));
        }

        _key = key;
    }

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        var output = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize));
        return output;
    }

    /// <exception cref="CryptographicException">Data was tampered with or the key changed.</exception>
    public byte[] Unprotect(ReadOnlySpan<byte> protectedData)
    {
        if (protectedData.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Protected data is too short.");
        }

        var plaintext = new byte[protectedData.Length - NonceSize - TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(
            protectedData[..NonceSize],
            protectedData[(NonceSize + TagSize)..],
            protectedData.Slice(NonceSize, TagSize),
            plaintext);
        return plaintext;
    }
}
