using System.Security.Cryptography;
using System.Text;
using OmniXterm.Core.Security;
using Xunit;

namespace OmniXterm.UnitTests.Security;

public sealed class BouncyCastleCryptoParityTests
{
    [Fact]
    public void Argon2id_Rfc9106AndVerifiedVaultKdbx4GoldenVectors_MatchExactBytes()
    {
        var rfcPassword = Enumerable.Repeat((byte)0x01, 32).ToArray();
        var rfcSalt = Enumerable.Repeat((byte)0x02, 16).ToArray();
        var rfcSecret = Enumerable.Repeat((byte)0x03, 8).ToArray();
        var rfcAd = Enumerable.Repeat((byte)0x04, 12).ToArray();

        Span<byte> rfcOut = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2id, rfcPassword, rfcSalt, 32, 3, 4, rfcOut, rfcSecret, rfcAd);
        Assert.Equal(
            Convert.FromHexString("0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659"),
            rfcOut.ToArray());

        var vaultPassword = Encoding.UTF8.GetBytes("correct-horse-battery-staple");
        var vaultSalt = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Span<byte> vaultOut = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2id, vaultPassword, vaultSalt, 4096, 3, 4, vaultOut);
        Assert.Equal(
            Convert.FromHexString("da73b4a855fba19c5f2aed08b8eeff55e38048016496b67bb090c223a42218e6"),
            vaultOut.ToArray());

        var kdbxComposite = SHA256.HashData("kdbx4-composite-key"u8);
        var kdbxSalt = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();
        Span<byte> kdbxOut = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2id, kdbxComposite, kdbxSalt, 64, 2, 1, kdbxOut);
        Assert.Equal(
            Convert.FromHexString("76e8bc337547df173a018597f296a7d73bf69443586dc9d733867a300f770a72"),
            kdbxOut.ToArray());
    }

    [Fact]
    public void Argon2d_VerifiedKdbx4GoldenVectors_MatchExactBytes()
    {
        var composite = SHA256.HashData("kdbx4-argon2d-composite"u8);
        var salt = Enumerable.Range(0xA0, 32).Select(i => (byte)i).ToArray();

        Span<byte> out1 = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2d, composite, salt, 64, 2, 1, out1);
        Assert.Equal(
            Convert.FromHexString("f54b262e84f6d82037a6ff292963715fa8e597202e0c7cb7f390462efa9bebfb"),
            out1.ToArray());

        Span<byte> out2 = stackalloc byte[32];
        Argon2Kdf.DeriveKey(Argon2Kind.Argon2d, composite, salt, 128, 3, 2, out2, "sec"u8, "ad"u8);
        Assert.Equal(
            Convert.FromHexString("1af8a0ee486a710c77e3be3df0bd878acd5782be47fd668602fd7e873234315f"),
            out2.ToArray());
    }

    [Theory]
    [InlineData("", 64, "786a02f742015903c6c6fd852552d272912f4740e15847618a86e217f71f5419d25e1031afee585313896444934eb04b903a685b1448b755d56f701afe9be2ce")]
    [InlineData("abc", 64, "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d17d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923")]
    [InlineData("", 32, "0e5751c026e543b2e8ab2eb06099daa1d1e5df47778f7787faab45cdf12fe3a8")]
    [InlineData("abc", 32, "bddd813c634239723171ef3fee98579b94964e3bb1cb3e427262c8c068d52319")]
    public void Blake2b_Rfc7693GoldenVectors_MatchExactBytes(string inputText, int digestLength, string expectedHex)
    {
        var input = Encoding.ASCII.GetBytes(inputText);
        var actual = new byte[digestLength];

        Blake2bHash.ComputeHash(input, actual);

        Assert.Equal(Convert.FromHexString(expectedHex), actual);
    }

    [Fact]
    public void ChaCha20_Rfc7539Section242AndKdbx4ChunkedGoldenVectors_MatchExactBytes()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] rfcNonce = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x4A, 0x00, 0x00, 0x00, 0x00];
        var plaintext = Encoding.ASCII.GetBytes(
            "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.");

        var ciphertext = new byte[plaintext.Length];
        ChaCha20StreamCipher.Transform(key, rfcNonce, plaintext, ciphertext, initialCounter: 1);

        var expectedRfc7539 = Convert.FromHexString(
            "6E2E359A2568F98041BA0728DD0D6981E97E7AEC1D4360C20A27AFCCFD9FAE0BF91B65C5524733AB8F593DABCD62B3571639D624E65152AB8F530C359F0861D807CA0DBF500D6A6156A38E088A22B65E52BC514D16CCF806818CE91AB77937365AF90BBF74A35BE6B40B8EEDF2785E42874D");
        Assert.Equal(expectedRfc7539, ciphertext);

        var kdbxNonce = Enumerable.Range(0x20, 12).Select(i => (byte)i).ToArray();
        var payload = Enumerable.Range(0, 211).Select(i => (byte)((i * 19 + 5) & 0xFF)).ToArray();
        var chunked = (byte[])payload.Clone();
        using var cipher = new ChaCha20StreamCipher(key, kdbxNonce, initialCounter: 0);
        int[] chunkSizes = [7, 57, 64, 1, 82];
        var offset = 0;
        foreach (var size in chunkSizes)
        {
            cipher.XorKeystream(chunked.AsSpan(offset, size));
            offset += size;
        }

        Assert.Equal(
            Convert.FromHexString("96ca7cda48be8dd4ab7b4c1626c490b205e7d21fa26ef86fdb453020d209a25c"),
            chunked[..32]);
        Assert.Equal(
            Convert.FromHexString("0ea562836257a56f8eab045316ebfd3a1e0137e8e0125f9c17349f1696e58e5f"),
            SHA256.HashData(chunked));

        cipher.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cipher.XorKeystream(chunked.AsSpan(0, 1)));
    }

    [Fact]
    public void Salsa20_Kdbx4EightByteNonceAndChunkedGoldenVector_MatchesExactBytes()
    {
        var key = SHA256.HashData("kdbx4-salsa20-inner-stream-key"u8);
        byte[] kdbxNonce = [0xE8, 0x30, 0x09, 0x4B, 0x97, 0x20, 0x5D, 0x2A];
        var payload = Enumerable.Range(0, 197).Select(i => (byte)((i * 23 + 3) & 0xFF)).ToArray();

        var chunked = (byte[])payload.Clone();
        using var cipher = new Salsa20StreamCipher(key, kdbxNonce);
        int[] chunkSizes = [13, 51, 64, 3, 66];
        var offset = 0;
        foreach (var size in chunkSizes)
        {
            cipher.XorKeystream(chunked.AsSpan(offset, size));
            offset += size;
        }

        Assert.Equal(
            Convert.FromHexString("3c2d809d2fe8fd92fe34b69c097f78b89f4d2c57813762c95c1b07d679ba4fb8"),
            chunked[..32]);
        Assert.Equal(
            Convert.FromHexString("5f13a6b782f5941888e98c05745535defdc4568156b5dfcbdc96550c363e4196"),
            SHA256.HashData(chunked));

        cipher.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cipher.XorKeystream(chunked.AsSpan(0, 1)));
    }
}
