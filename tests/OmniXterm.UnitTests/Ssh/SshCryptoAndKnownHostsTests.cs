using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Crypto;
using OmniXterm.Protocols.Ssh.KnownHosts;
using Renci.SshNet;
using Renci.SshNet.Common;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshCryptoAndKnownHostsTests
{
    [Fact]
    public void SshCryptoPolicy_Default_Enforces_Modern_Algorithms_And_Strips_Legacy()
    {
        var info = new ConnectionInfo("example.com", 22, "ops", new NoneAuthenticationMethod("ops"));
        SshCryptoPolicy.Apply(info, allowLegacyCrypto: false);

        Assert.Contains("curve25519-sha256", info.KeyExchangeAlgorithms.Keys);
        Assert.DoesNotContain("diffie-hellman-group14-sha1", info.KeyExchangeAlgorithms.Keys);
        Assert.DoesNotContain("diffie-hellman-group1-sha1", info.KeyExchangeAlgorithms.Keys);
        Assert.DoesNotContain("diffie-hellman-group-exchange-sha1", info.KeyExchangeAlgorithms.Keys);

        Assert.Contains("ssh-ed25519", info.HostKeyAlgorithms.Keys);
        Assert.Contains("rsa-sha2-512", info.HostKeyAlgorithms.Keys);
        Assert.DoesNotContain("ssh-rsa", info.HostKeyAlgorithms.Keys);
        Assert.DoesNotContain("ssh-rsa-cert-v01@openssh.com", info.HostKeyAlgorithms.Keys);

        Assert.Contains("chacha20-poly1305@openssh.com", info.Encryptions.Keys);
        Assert.Contains("aes256-gcm@openssh.com", info.Encryptions.Keys);
        Assert.DoesNotContain("aes128-cbc", info.Encryptions.Keys);
        Assert.DoesNotContain("3des-cbc", info.Encryptions.Keys);

        Assert.Contains("hmac-sha2-256-etm@openssh.com", info.HmacAlgorithms.Keys);
        Assert.DoesNotContain("hmac-sha1", info.HmacAlgorithms.Keys);
        Assert.DoesNotContain("hmac-sha1-etm@openssh.com", info.HmacAlgorithms.Keys);
    }

    [Fact]
    public void SshCryptoPolicy_AllowLegacyCrypto_Preserves_Legacy_After_Modern()
    {
        var info = new ConnectionInfo("legacy-switch.local", 22, "admin", new NoneAuthenticationMethod("admin"));
        SshCryptoPolicy.Apply(info, allowLegacyCrypto: true);

        Assert.Contains("ssh-ed25519", info.HostKeyAlgorithms.Keys);
        Assert.Contains("ssh-rsa", info.HostKeyAlgorithms.Keys);
        Assert.Contains("aes128-cbc", info.Encryptions.Keys);
        Assert.Contains("3des-cbc", info.Encryptions.Keys);
        Assert.Contains("diffie-hellman-group14-sha1", info.KeyExchangeAlgorithms.Keys);
        Assert.Contains("hmac-sha1", info.HmacAlgorithms.Keys);
    }

    [Fact]
    public void KnownHostsHostMatcher_Matches_OpenSsh_Hashed_Hostname_And_Bracketed_Port()
    {
        byte[] salt = RandomNumberGenerator.GetBytes(20);
        string canonical = "[bastion.example.internal]:2222";
        byte[] expectedMac = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(canonical));
        string hashedEntry = $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(expectedMac)}";

        Assert.True(KnownHostsHostMatcher.MatchesPatternList(hashedEntry, "bastion.example.internal", 2222));
        Assert.False(KnownHostsHostMatcher.MatchesPatternList(hashedEntry, "bastion.example.internal", 22));
        Assert.False(KnownHostsHostMatcher.MatchesPatternList(hashedEntry, "other.example.internal", 2222));

        Assert.True(KnownHostsHostMatcher.MatchesPatternList("*.example.com,!bad.example.com", "web01.example.com", 22));
        Assert.False(KnownHostsHostMatcher.MatchesPatternList("*.example.com,!bad.example.com", "bad.example.com", 22));
    }

    [Fact]
    public async Task KnownHostsStore_Tofu_Save_Match_Mismatch_And_Revoked()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ox-kh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string khPath = Path.Combine(tempDir, "known_hosts");
            var store = new KnownHostsStore(khPath);
            byte[] keyA = Encoding.UTF8.GetBytes("synthetic-ed25519-host-key-blob-A");
            byte[] keyB = Encoding.UTF8.GetBytes("synthetic-ed25519-host-key-blob-B");

            KnownHostCheckResult unknown = await store.VerifyAsync("srv01.internal", 2222, "ssh-ed25519", keyA);
            Assert.Equal(KnownHostStatus.Unknown, unknown.Status);
            Assert.StartsWith("SHA256:", unknown.ReceivedFingerprint, StringComparison.Ordinal);
            Assert.Null(unknown.ExpectedFingerprint);

            await store.SaveHostKeyAsync("srv01.internal", 2222, "ssh-ed25519", keyA);

            KnownHostCheckResult matched = await store.VerifyAsync("srv01.internal", 2222, "ssh-ed25519", keyA);
            Assert.Equal(KnownHostStatus.Matched, matched.Status);

            KnownHostCheckResult mismatch = await store.VerifyAsync("srv01.internal", 2222, "ssh-ed25519", keyB);
            Assert.Equal(KnownHostStatus.Mismatch, mismatch.Status);
            Assert.Equal(KnownHostsStore.ComputeSha256Fingerprint(keyA), mismatch.ExpectedFingerprint);
            Assert.Equal(KnownHostsStore.ComputeSha256Fingerprint(keyB), mismatch.ReceivedFingerprint);

            // Append a revoked entry for a different host
            byte[] revokedKey = Encoding.UTF8.GetBytes("revoked-host-key-blob");
            await File.AppendAllTextAsync(
                khPath,
                $"@revoked revoked.internal ssh-ed25519 {Convert.ToBase64String(revokedKey)}\n");

            KnownHostCheckResult revoked = await store.VerifyAsync("revoked.internal", 22, "ssh-ed25519", revokedKey);
            Assert.Equal(KnownHostStatus.Revoked, revoked.Status);

            // @revoked MUST win even when an earlier line matched the exact same key.
            await File.AppendAllTextAsync(
                khPath,
                $"@revoked [srv01.internal]:2222 ssh-ed25519 {Convert.ToBase64String(keyA)}\n");
            KnownHostCheckResult revokedOverMatch = await store.VerifyAsync("srv01.internal", 2222, "ssh-ed25519", keyA);
            Assert.Equal(KnownHostStatus.Revoked, revokedOverMatch.Status);

            // Protocol-layer MITM hard block: even if callback returns AcceptOnce/AcceptAndSave, CanTrust MUST stay false.
            var mitmArgs = (HostKeyEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(HostKeyEventArgs));
            typeof(HostKeyEventArgs).GetProperty(nameof(HostKeyEventArgs.HostKeyName))!.SetValue(mitmArgs, "ssh-ed25519");
            typeof(HostKeyEventArgs).GetProperty(nameof(HostKeyEventArgs.HostKey))!.SetValue(mitmArgs, keyB);
            mitmArgs.CanTrust = true;

            bool sawMismatchChallenge = false;
            SshHostKeyVerifierAdapter.VerifyHostKey(
                store,
                "srv01.internal",
                2222,
                mitmArgs,
                challenge =>
                {
                    sawMismatchChallenge = challenge.IsKeyMismatch;
                    return Task.FromResult(HostKeyDecision.AcceptOnce);
                },
                CancellationToken.None);
            Assert.True(sawMismatchChallenge);
            Assert.False(mitmArgs.CanTrust);

            // Oversized known_hosts (> 16 MiB) must fail-closed with InvalidDataException instead of Unknown.
            string oversizedPath = Path.Combine(tempDir, "oversized_known_hosts");
            await using (var fs = new FileStream(oversizedPath, FileMode.Create, FileAccess.Write))
            {
                fs.SetLength((16L * 1024 * 1024) + 16);
            }

            var oversizedStore = new KnownHostsStore(oversizedPath);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                oversizedStore.VerifyAsync("srv01.internal", 22, "ssh-ed25519", keyA));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
