using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Keys;
using Renci.SshNet;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshKeyServiceTests
{
    private readonly SshKeyService _service = new();

    [Theory]
    [InlineData(SshKeyAlgorithm.Ed25519, "ssh-ed25519", 256)]
    [InlineData(SshKeyAlgorithm.EcdsaP256, "ecdsa-sha2-nistp256", 256)]
    [InlineData(SshKeyAlgorithm.EcdsaP384, "ecdsa-sha2-nistp384", 384)]
    [InlineData(SshKeyAlgorithm.EcdsaP521, "ecdsa-sha2-nistp521", 521)]
    [InlineData(SshKeyAlgorithm.Rsa2048, "ssh-rsa", 2048)]
    public void Generate_Produces_Valid_SshNet_Compatible_Keys_And_Fingerprints(
        SshKeyAlgorithm algorithm,
        string expectedAlgPrefix,
        int expectedBits)
    {
        using GeneratedKeyPair pair = _service.Generate(algorithm, "unit-test@omnixterm", passphrase: null);

        Assert.Equal(algorithm, pair.Algorithm);
        Assert.StartsWith(expectedAlgPrefix + " ", pair.PublicKeyAuthorizedLine, StringComparison.Ordinal);
        Assert.EndsWith(" unit-test@omnixterm", pair.PublicKeyAuthorizedLine, StringComparison.Ordinal);
        Assert.StartsWith("SHA256:", pair.Sha256Fingerprint, StringComparison.Ordinal);
        Assert.DoesNotContain("=", pair.Sha256Fingerprint, StringComparison.Ordinal);

        // Verify ComputeSha256Fingerprint matches both authorized_keys line and raw public blob.
        string fpFromLine = _service.ComputeSha256Fingerprint(Encoding.UTF8.GetBytes(pair.PublicKeyAuthorizedLine));
        Assert.Equal(pair.Sha256Fingerprint, fpFromLine);

        SshPublicKeyInfo info = _service.InspectPrivateKey(pair.PrivateKeyBytes, null);
        Assert.Equal(expectedAlgPrefix, info.Algorithm);
        Assert.Equal(expectedBits, info.KeyBits);
        Assert.Equal(pair.Sha256Fingerprint, _service.ComputeSha256Fingerprint(info.PublicKeyBlob));

        // Verify SSH.NET can load the generated OpenSSH private key directly.
        using var stream = new MemoryStream(pair.PrivateKeyBytes.ToArray());
        using var sshNetKey = new PrivateKeyFile(stream);
        Assert.NotEmpty(sshNetKey.HostKeyAlgorithms);
    }

    [Fact]
    public void Generate_Rsa4096_With_Passphrase_Works_With_SshNet_And_Rejects_Wrong_Passphrase()
    {
        const string passphrase = "correct-horse-battery-staple";
        using GeneratedKeyPair pair = _service.Generate(SshKeyAlgorithm.Rsa4096, "rsa4k@test", passphrase);

        SshPublicKeyInfo info = _service.InspectPrivateKey(pair.PrivateKeyBytes, passphrase);
        Assert.Equal("ssh-rsa", info.Algorithm);
        Assert.Equal(4096, info.KeyBits);
        Assert.Equal(pair.Sha256Fingerprint, info.Sha256Fingerprint);

        // Verify SSH.NET decrypts our OpenSSH bcrypt + aes256-ctr key directly!
        using var stream = new MemoryStream(pair.PrivateKeyBytes.ToArray());
        using var sshNetKey = new PrivateKeyFile(stream, passphrase);
        Assert.NotEmpty(sshNetKey.HostKeyAlgorithms);

        byte[] copy = pair.PrivateKeyBytes.ToArray();
        Assert.Throws<CryptographicException>(() => _service.InspectPrivateKey(copy, "wrong-passphrase"));
        Assert.Throws<CryptographicException>(() => _service.InspectPrivateKey(copy, null));
    }

    [Fact]
    public void Convert_Ed25519_RoundTrips_Across_OpenSsh_Pkcs8_PpkV3_And_PpkV2_Encrypted_And_Plain()
    {
        using GeneratedKeyPair generated = _service.Generate(SshKeyAlgorithm.Ed25519, "ed-convert@test", "pass-in");
        string expectedFp = generated.Sha256Fingerprint;

        // OpenSSH (encrypted) -> PKCS#8 (encrypted)
        string pkcs8Enc = _service.ConvertPrivateKey(generated.PrivateKeyBytes, "pass-in", SshKeyFormat.Pkcs8Pem, "pass-p8");
        Assert.Contains("BEGIN ENCRYPTED PRIVATE KEY", pkcs8Enc, StringComparison.Ordinal);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), "pass-p8").Sha256Fingerprint);
        Assert.Throws<CryptographicException>(() => _service.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), "bad"));

        // PKCS#8 (encrypted) -> PPK v3 (encrypted Argon2id)
        string ppkV3Enc = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), "pass-p8", SshKeyFormat.PuttyPpkV3, "pass-ppk3");
        Assert.Contains("PuTTY-User-Key-File-3: ssh-ed25519", ppkV3Enc, StringComparison.Ordinal);
        Assert.Contains("Key-Derivation: Argon2id", ppkV3Enc, StringComparison.Ordinal);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV3Enc), "pass-ppk3").Sha256Fingerprint);
        Assert.Throws<CryptographicException>(() => _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV3Enc), "bad"));

        // PPK v3 (encrypted) -> PPK v2 (encrypted SHA-1 KDF + HMAC-SHA1)
        string ppkV2Enc = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(ppkV3Enc), "pass-ppk3", SshKeyFormat.PuttyPpkV2, "pass-ppk2");
        Assert.Contains("PuTTY-User-Key-File-2: ssh-ed25519", ppkV2Enc, StringComparison.Ordinal);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV2Enc), "pass-ppk2").Sha256Fingerprint);
        Assert.Throws<CryptographicException>(() => _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV2Enc), "bad"));

        // PPK v2 (encrypted) -> unencrypted OpenSSH -> SSH.NET loadable
        string openSshPlain = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(ppkV2Enc), "pass-ppk2", SshKeyFormat.OpenSsh, null);
        Assert.Contains("BEGIN OPENSSH PRIVATE KEY", openSshPlain, StringComparison.Ordinal);
        byte[] openSshPlainBytes = Encoding.UTF8.GetBytes(openSshPlain);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(openSshPlainBytes, null).Sha256Fingerprint);
        using var sshNetKey = new PrivateKeyFile(new MemoryStream(openSshPlainBytes));
        Assert.NotEmpty(sshNetKey.HostKeyAlgorithms);

        // Traditional SEC1 PEM is not defined for Ed25519.
        Assert.Throws<NotSupportedException>(() =>
            _service.ConvertPrivateKey(openSshPlainBytes, null, SshKeyFormat.Sec1Pem, null));
    }

    [Theory]
    [InlineData(SshKeyAlgorithm.EcdsaP256)]
    [InlineData(SshKeyAlgorithm.EcdsaP384)]
    [InlineData(SshKeyAlgorithm.EcdsaP521)]
    [InlineData(SshKeyAlgorithm.Rsa2048)]
    public void Convert_Ecdsa_And_Rsa_RoundTrip_Including_Traditional_Sec1_Pkcs1_And_PpkV2_V3(SshKeyAlgorithm algorithm)
    {
        using GeneratedKeyPair generated = _service.Generate(algorithm, "roundtrip@test", null);
        string expectedFp = generated.Sha256Fingerprint;

        string sec1Enc = _service.ConvertPrivateKey(generated.PrivateKeyBytes, null, SshKeyFormat.Sec1Pem, "sec1-pass");
        Assert.Contains("PRIVATE KEY-----", sec1Enc, StringComparison.Ordinal);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(sec1Enc), "sec1-pass").Sha256Fingerprint);

        string pkcs8Plain = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(sec1Enc), "sec1-pass", SshKeyFormat.Pkcs8Pem, null);
        Assert.Contains("BEGIN PRIVATE KEY", pkcs8Plain, StringComparison.Ordinal);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(pkcs8Plain), null).Sha256Fingerprint);

        string ppkV3Plain = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(pkcs8Plain), null, SshKeyFormat.PuttyPpkV3, null);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV3Plain), null).Sha256Fingerprint);

        string ppkV2Plain = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(ppkV3Plain), null, SshKeyFormat.PuttyPpkV2, null);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(Encoding.UTF8.GetBytes(ppkV2Plain), null).Sha256Fingerprint);

        string backToOpenSsh = _service.ConvertPrivateKey(Encoding.UTF8.GetBytes(ppkV2Plain), null, SshKeyFormat.OpenSsh, "final-pass");
        byte[] finalBytes = Encoding.UTF8.GetBytes(backToOpenSsh);
        Assert.Equal(expectedFp, _service.InspectPrivateKey(finalBytes, "final-pass").Sha256Fingerprint);
        using var sshNetKey = new PrivateKeyFile(new MemoryStream(finalBytes), "final-pass");
        Assert.NotEmpty(sshNetKey.HostKeyAlgorithms);
    }

    [Fact]
    public void Fingerprint_Matches_Windows_OpenSsh_SshKeygen_When_Installed()
    {
        string sshKeygenPath = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh-keygen.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(sshKeygenPath))
        {
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"oxt-keygen-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using GeneratedKeyPair pair = _service.Generate(SshKeyAlgorithm.Ed25519, "interop@omnixterm", "test-pass-123");
            string pubPath = Path.Combine(tempDir, "id_ed25519.pub");
            string privPath = Path.Combine(tempDir, "id_ed25519");
            File.WriteAllText(pubPath, pair.PublicKeyAuthorizedLine + "\n", new UTF8Encoding(false));
            File.WriteAllBytes(privPath, pair.PrivateKeyBytes.ToArray());

            string pubOut = RunProcess(sshKeygenPath, $"-lf \"{pubPath}\"");
            Assert.Contains(pair.Sha256Fingerprint, pubOut, StringComparison.Ordinal);

            // Also verify ssh-keygen can decrypt our encrypted OpenSSH private key and extract the exact same pubkey!
            string extractedPub = RunProcess(sshKeygenPath, $"-y -P \"test-pass-123\" -f \"{privPath}\"");
            Assert.StartsWith(pair.PublicKeyAuthorizedLine.Split(' ')[0] + " " + pair.PublicKeyAuthorizedLine.Split(' ')[1], extractedPub.Trim(), StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private static string RunProcess(string fileName, string arguments)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        proc.Start();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10_000);
        Assert.True(proc.ExitCode == 0, $"ssh-keygen failed ({proc.ExitCode}): {stderr}");
        return stdout;
    }
}
