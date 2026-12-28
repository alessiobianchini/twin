using System.Security.Cryptography;
using System.Text;
using Twin.Mcp.Productivity.Security;

namespace Twin.Mcp.Productivity.Tests;

public class TokenProtectorTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void Protected_data_round_trips_and_is_not_plaintext()
    {
        var protector = new TokenProtector(NewKey());
        var secret = Encoding.UTF8.GetBytes("refresh-token-cache");

        var protectedData = protector.Protect(secret);

        Assert.False(protectedData.AsSpan().IndexOf(secret) >= 0);
        Assert.Equal(secret, protector.Unprotect(protectedData));
    }

    [Fact]
    public void Same_input_encrypts_differently_each_time()
    {
        var protector = new TokenProtector(NewKey());

        Assert.NotEqual(protector.Protect("x"u8), protector.Protect("x"u8));
    }

    [Fact]
    public void Tampered_data_is_rejected()
    {
        var protector = new TokenProtector(NewKey());
        var protectedData = protector.Protect("cache"u8);
        protectedData[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(protectedData));
    }

    [Fact]
    public void Data_from_another_key_is_rejected()
    {
        var protectedData = new TokenProtector(NewKey()).Protect("cache"u8);

        Assert.ThrowsAny<CryptographicException>(() => new TokenProtector(NewKey()).Unprotect(protectedData));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-base64!")]
    [InlineData("AAAA")]
    public void Key_must_be_32_bytes_of_base64(string key) =>
        Assert.Throws<ArgumentException>(() => new TokenProtector(key));
}
