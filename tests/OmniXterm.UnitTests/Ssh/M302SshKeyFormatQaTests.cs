using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Keys;
using Org.BouncyCastle.Math;
using Xunit;
using static OmniXterm.UnitTests.Ssh.M302SshQaTestHelpers;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M302SshKeyFormatQaTests
{
    private readonly SshKeyService _keyService = new();

    [Theory]
    [InlineData(SshKeyFormat.PuttyPpkV3, null)]
    [InlineData(SshKeyFormat.PuttyPpkV3, "ppk3-secret-pass")]
    [InlineData(SshKeyFormat.PuttyPpkV2, null)]
    [InlineData(SshKeyFormat.PuttyPpkV2, "ppk2-secret-pass")]
    public void PuttyPpk_Rejects_Tampered_Mac_Tampered_Comment_And_Tampered_PrivateLines(
        SshKeyFormat ppkFormat,
        string? passphrase)
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "tamper-test@192.0.2.2", null);
        string ppk = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, null, ppkFormat, passphrase);

        SshPublicKeyInfo validInfo = _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(ppk), passphrase);
        Assert.Equal(pair.Sha256Fingerprint, validInfo.Sha256Fingerprint);

        string tamperedMac = TamperPrivateMacLine(ppk);
        Assert.Throws<CryptographicException>(() =>
            _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(tamperedMac), passphrase));
        Assert.Throws<CryptographicException>(() =>
            _keyService.ConvertPrivateKey(Encoding.UTF8.GetBytes(tamperedMac), passphrase, SshKeyFormat.OpenSsh, null));

        string tamperedComment = ppk.Replace("Comment: tamper-test@192.0.2.2", "Comment: evil-comment@192.0.2.9", StringComparison.Ordinal);
        Assert.NotEqual(ppk, tamperedComment);
        Assert.Throws<CryptographicException>(() =>
            _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(tamperedComment), passphrase));

        string tamperedPrivateLines = TamperFirstPrivateDataLine(ppk);
        Assert.ThrowsAny<Exception>(() =>
            _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(tamperedPrivateLines), passphrase));

        if (passphrase is not null)
        {
            Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(ppk), "wrong-pass"));
            Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(ppk), null));
            Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(ppk), string.Empty));
        }
    }

    [Fact]
    public void KeyService_Rejects_WrongPassphrase_MalformedInput_And_DisposedKeyPair_Zeroes_Memory()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.EcdsaP256, "dispose@192.0.2.3", "enc-pass");
        string sec1Enc = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, "enc-pass", SshKeyFormat.Sec1Pem, "sec1-pass");
        string pkcs8Enc = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, "enc-pass", SshKeyFormat.Pkcs8Pem, "pkcs8-pass");

        Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(sec1Enc), "wrong"));
        Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(sec1Enc), null));
        Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), "wrong"));
        Assert.Throws<CryptographicException>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), null));

        Assert.ThrowsAny<Exception>(() => _keyService.InspectPrivateKey(ReadOnlySpan<byte>.Empty, null));
        Assert.ThrowsAny<Exception>(() => _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes("not-a-valid-key"), null));
        Assert.ThrowsAny<Exception>(() => _keyService.ComputeSha256Fingerprint(ReadOnlySpan<byte>.Empty));

        byte[] backingCopyBefore = pair.PrivateKeyBytes.ToArray();
        Assert.Contains(backingCopyBefore, b => b != 0);
        pair.Dispose();
        pair.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = pair.PrivateKeyBytes.Length);
    }

    [Fact]
    public void PuttyPpkV3_Document_With_Excessive_Argon2_Header_Is_Rejected_FailClosed()
    {
        using GeneratedKeyPair pair = _keyService.Generate(SshKeyAlgorithm.Ed25519, "dos-kdf@192.0.2.4", null);
        string validEncPpk = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, null, SshKeyFormat.PuttyPpkV3, "pass");
        string hugeMemoryPpk = ReplaceHeaderLine(validEncPpk, "Argon2-Memory:", "Argon2-Memory: 999999");

        Assert.Throws<FormatException>(() =>
            _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(hugeMemoryPpk), "pass"));
    }

    [Fact]
    public void KeyLimits_Rejects_NonPositive_Rsa_Parameters_And_Boundary_Size_And_Bcrypt_Caps()
    {
        BigInteger valid = BigInteger.ValueOf(17);
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(BigInteger.Zero, valid, valid, valid, valid));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(valid, BigInteger.Zero, valid, valid, valid));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(valid, valid, BigInteger.Zero, valid, valid));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(valid, valid, valid, BigInteger.One, valid));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(valid, valid, valid, valid, BigInteger.One));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateRsaParameters(valid, valid, valid, BigInteger.ValueOf(-7), valid));

        Assert.Throws<FormatException>(() => SshKeyLimits.ValidatePrivateKeySize(SshKeyLimits.MaxPrivateKeyBytes + 1));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateBcryptParameters(SshKeyLimits.MaxSaltBytes + 1, 16));
        Assert.Throws<FormatException>(() => SshKeyLimits.ValidateBcryptParameters(16, SshKeyLimits.MaxBcryptRounds + 1));
    }

    private static string ReplaceHeaderLine(string text, string prefix, string replacement)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                lines[i] = replacement + (lines[i].EndsWith('\r') ? "\r" : string.Empty);
                return string.Join('\n', lines);
            }
        }

        throw new InvalidOperationException($"Header '{prefix}' not found.");
    }
}
