using System.Security.Cryptography;
using System.Text;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class Argon2idTests
{
    [Fact]
    public void DeriveKey_MatchesRfc9106Section53TestVector()
    {
        var password = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var salt = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var secret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        var associatedData = Enumerable.Repeat((byte)0x04, 12).ToArray();

        Span<byte> output = stackalloc byte[32];
        Argon2Kdf.DeriveKey(
            password,
            salt,
            memoryKiB: 32,
            iterations: 3,
            parallelism: 4,
            output,
            secret,
            associatedData);

        var expected = Convert.FromHexString("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659");
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void DeriveKey_DefaultProductionParameters_ProducesDeterministic32ByteKey()
    {
        var password = Encoding.UTF8.GetBytes("correct-horse-battery-staple");
        var salt = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

        Span<byte> key1 = stackalloc byte[32];
        Span<byte> key2 = stackalloc byte[32];
        Argon2Kdf.DeriveKey(password, salt, memoryKiB: 65_536, iterations: 3, parallelism: 4, key1);
        Argon2Kdf.DeriveKey(password, salt, memoryKiB: 65_536, iterations: 3, parallelism: 4, key2);

        Assert.Equal(key1.ToArray(), key2.ToArray());
        Assert.Contains(key1.ToArray(), b => b != 0);
    }

    [Fact]
    public void DeriveKey_InvalidOrDosParameters_ThrowsArgumentOutOfRangeException()
    {
        var output = new byte[32];
        var password = "pw"u8.ToArray();
        var salt = new byte[32];

        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 16, 3, 4, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 64, 0, 1, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 64, 1, 0, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 32, 1, 0x40000000, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 524_289, 1, 1, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 64, 65, 1, output));
        Assert.Throws<ArgumentOutOfRangeException>(() => Argon2Kdf.DeriveKey(password, salt, 512, 1, 65, output));
    }

    [Fact]
    public void ZeroingByteBufferWriter_ZeroesUnderlyingBufferOnResizeAndDispose()
    {
        var writer = new ZeroingByteBufferWriter(16);
        var span = writer.GetSpan(16);
        span.Fill(0xAA);
        writer.Advance(16);

        var larger = writer.GetSpan(1024);
        larger[..16].Fill(0xBB);
        writer.Advance(16);

        var memoryBeforeDispose = writer.WrittenSpan.ToArray();
        Assert.All(memoryBeforeDispose[..16], b => Assert.Equal((byte)0xAA, b));

        writer.Dispose();
        Assert.Equal(0, writer.WrittenSpan.Length);
    }
}
