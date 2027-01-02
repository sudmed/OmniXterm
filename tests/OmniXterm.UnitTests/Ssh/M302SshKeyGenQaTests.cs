using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Keys;
using Xunit;
using static OmniXterm.UnitTests.Ssh.M302SshQaTestHelpers;

namespace OmniXterm.UnitTests.Ssh;

public sealed class M302SshKeyGenQaTests
{
    private readonly SshKeyService _keyService = new();

    [Fact]
    public void ComputeSha256Fingerprint_Matches_Rfc8032_Vector1_RawBlob_And_AuthorizedKeyLine()
    {
        // RFC 8032 Section 7.1 TEST 1 public key (32 bytes).
        byte[] rfc8032PubKey = Convert.FromHexString(
            "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");

        byte[] algBytes = Encoding.ASCII.GetBytes("ssh-ed25519");
        byte[] wireBlob = new byte[4 + algBytes.Length + 4 + rfc8032PubKey.Length];
        BinaryPrimitives.WriteUInt32BigEndian(wireBlob.AsSpan(0, 4), (uint)algBytes.Length);
        algBytes.CopyTo(wireBlob.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(wireBlob.AsSpan(4 + algBytes.Length, 4), (uint)rfc8032PubKey.Length);
        rfc8032PubKey.CopyTo(wireBlob.AsSpan(8 + algBytes.Length));

        string expectedFp = "SHA256:" + Convert.ToBase64String(SHA256.HashData(wireBlob)).TrimEnd('=');
        string authorizedLine = $"ssh-ed25519 {Convert.ToBase64String(wireBlob)} rfc8032-vector1@192.0.2.1";

        Assert.Equal(expectedFp, _keyService.ComputeSha256Fingerprint(wireBlob));
        Assert.Equal(expectedFp, _keyService.ComputeSha256Fingerprint(Encoding.UTF8.GetBytes(authorizedLine)));
    }

    [Theory]
    [InlineData(SshKeyAlgorithm.Ed25519, "ssh-ed25519", 256, false, false)]
    [InlineData(SshKeyAlgorithm.EcdsaP256, "ecdsa-sha2-nistp256", 256, true, true)]
    [InlineData(SshKeyAlgorithm.EcdsaP384, "ecdsa-sha2-nistp384", 384, true, true)]
    [InlineData(SshKeyAlgorithm.EcdsaP521, "ecdsa-sha2-nistp521", 521, true, true)]
    [InlineData(SshKeyAlgorithm.Rsa2048, "ssh-rsa", 2048, true, true)]
    [InlineData(SshKeyAlgorithm.Rsa4096, "ssh-rsa", 4096, true, true)]
    public void Generated_And_Converted_Keys_Match_Real_SshKeygen_Across_All_Algorithms(
        SshKeyAlgorithm algorithm,
        string expectedAlgorithm,
        int expectedBits,
        bool supportsPkcs8InSshKeygen,
        bool supportsSec1)
    {
        string? sshKeygenPath = FindSshKeygenOnSystem();
        if (sshKeygenPath is null)
        {
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"oxt-qa-keygen-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string passphrase = "qa-passphrase-!234";
            using GeneratedKeyPair pair = _keyService.Generate(algorithm, "qa@192.0.2.10", passphrase);
            VerifyOpenSshWithSshKeygen(sshKeygenPath, tempDir, pair, expectedAlgorithm, expectedBits, passphrase);
            VerifyConvertedPemWithSshKeygen(sshKeygenPath, tempDir, pair, passphrase, supportsPkcs8InSshKeygen, supportsSec1);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static void VerifyOpenSshWithSshKeygen(
        string sshKeygenPath,
        string tempDir,
        GeneratedKeyPair pair,
        string expectedAlgorithm,
        int expectedBits,
        string passphrase)
    {
        string pubPath = Path.Combine(tempDir, "id.pub");
        string openSshEncPath = Path.Combine(tempDir, "id_openssh_enc");
        File.WriteAllText(pubPath, pair.PublicKeyAuthorizedLine + "\n", new UTF8Encoding(false));
        File.WriteAllBytes(openSshEncPath, pair.PrivateKeyBytes.ToArray());

        string lfOutput = RunProcess(sshKeygenPath, $"-lf \"{pubPath}\"");
        Assert.Contains(pair.Sha256Fingerprint, lfOutput, StringComparison.Ordinal);
        Assert.StartsWith($"{expectedBits} ", lfOutput.Trim(), StringComparison.Ordinal);

        string[] pubParts = pair.PublicKeyAuthorizedLine.Split(' ');
        string expectedPubPrefix = $"{pubParts[0]} {pubParts[1]}";
        Assert.Equal(expectedAlgorithm, pubParts[0]);

        string extracted = RunProcess(sshKeygenPath, $"-y -P \"{passphrase}\" -f \"{openSshEncPath}\"");
        Assert.StartsWith(expectedPubPrefix, extracted.Trim(), StringComparison.Ordinal);
    }

    private void VerifyConvertedPemWithSshKeygen(
        string sshKeygenPath,
        string tempDir,
        GeneratedKeyPair pair,
        string passphrase,
        bool supportsPkcs8InSshKeygen,
        bool supportsSec1)
    {
        string[] pubParts = pair.PublicKeyAuthorizedLine.Split(' ');
        string expectedPubPrefix = $"{pubParts[0]} {pubParts[1]}";

        string pkcs8Plain = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, passphrase, SshKeyFormat.Pkcs8Pem, null);
        Assert.Contains("BEGIN PRIVATE KEY", pkcs8Plain, StringComparison.Ordinal);
        Assert.Equal(pair.Sha256Fingerprint, _keyService.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Plain), null).Sha256Fingerprint);

        if (supportsPkcs8InSshKeygen)
        {
            string pkcs8PlainPath = Path.Combine(tempDir, "id_pkcs8.pem");
            File.WriteAllText(pkcs8PlainPath, pkcs8Plain, new UTF8Encoding(false));
            Assert.StartsWith(expectedPubPrefix, RunProcess(sshKeygenPath, $"-y -f \"{pkcs8PlainPath}\"").Trim(), StringComparison.Ordinal);
        }
        else
        {
            // RFC 8410 id-Ed25519 OID 1.3.101.112 DER encoding: 06 03 2B 65 70
            string b64Body = string.Concat(
                pkcs8Plain.Split('\n').Where(l => !l.StartsWith("-----", StringComparison.Ordinal)).Select(l => l.Trim()));
            byte[] der = Convert.FromBase64String(b64Body);
            Assert.True(der.AsSpan().IndexOf(new byte[] { 0x06, 0x03, 0x2B, 0x65, 0x70 }) >= 0);
        }

        if (supportsSec1)
        {
            string sec1PlainPath = Path.Combine(tempDir, "id_sec1.pem");
            string sec1Plain = _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, passphrase, SshKeyFormat.Sec1Pem, null);
            File.WriteAllText(sec1PlainPath, sec1Plain, new UTF8Encoding(false));
            Assert.StartsWith(expectedPubPrefix, RunProcess(sshKeygenPath, $"-y -f \"{sec1PlainPath}\"").Trim(), StringComparison.Ordinal);
        }
    }
}
