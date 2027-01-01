using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Protocols.Ssh;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class M3ProtocolsContractsTests
{
    [Fact]
    public void M3_Protocol_Contract_Interfaces_Exist_In_ZeroDep_Contracts_Assembly()
    {
        Type[] requiredContracts =
        [
            typeof(ISshTransport),
            typeof(ISftpClient),
            typeof(ITransferQueue),
            typeof(ISshKeyService),
            typeof(ISshAgent),
            typeof(ITunnelManager),
            typeof(IHostHealthMonitor),
        ];

        foreach (Type contract in requiredContracts)
        {
            Assert.True(contract.IsInterface, $"{contract.FullName} must be an interface.");
            Assert.Equal("OmniXterm.Contracts.Protocols", contract.Namespace);
        }

        Assert.True(typeof(IPtySession).IsAssignableFrom(typeof(ISshTransport)));
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(ISftpClient)));
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(ISshAgent)));
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(ITunnelManager)));
        Assert.True(typeof(IAsyncDisposable).IsAssignableFrom(typeof(IHostHealthMonitor)));
    }

    [Fact]
    public void GeneratedKeyPair_Zeros_PrivateKeyBytes_And_Throws_After_Dispose()
    {
        byte[] backing = Encoding.UTF8.GetBytes("PRIVATE-KEY-MATERIAL-TEST-ONLY");
        var keyPair = new GeneratedKeyPair(
            SshKeyAlgorithm.Ed25519,
            backing,
            "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAITestKey user@host",
            "SHA256:abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG",
            "user@host");

        Assert.Equal(SshKeyAlgorithm.Ed25519, keyPair.Algorithm);
        Assert.Equal(backing.Length, keyPair.PrivateKeyBytes.Length);

        keyPair.Dispose();

        Assert.All(backing, b => Assert.Equal((byte)0, b));
        Assert.Throws<ObjectDisposedException>(() => _ = keyPair.PrivateKeyBytes.Length);
    }

    [Fact]
    public void SshProtocolModule_Exposes_Modern_Crypto_Defaults_And_SshNet_Version()
    {
        Assert.Equal("OmniXterm.Protocols.Ssh", SshProtocolModule.ModuleName);
        Assert.False(string.IsNullOrWhiteSpace(SshProtocolModule.SshNetAssemblyVersion));
        Assert.NotEqual("unknown", SshProtocolModule.SshNetAssemblyVersion);

        Assert.Contains("ssh-ed25519", SshProtocolModule.DefaultModernHostKeyAlgorithms);
        Assert.Contains("chacha20-poly1305@openssh.com", SshProtocolModule.DefaultModernCiphers);
        Assert.Contains("curve25519-sha256", SshProtocolModule.DefaultModernKexAlgorithms);
        Assert.DoesNotContain("ssh-rsa", SshProtocolModule.DefaultModernHostKeyAlgorithms);
        Assert.DoesNotContain("3des-cbc", SshProtocolModule.DefaultModernCiphers);
    }

    [Fact]
    public void Docker_OpenSsh_SshdConfig_Enables_Forwarding_KbdInteractive_And_Sftp()
    {
        string repoRoot = SolutionPolicyTests.FindRepoRoot();
        string sshdConfigPath = Path.Combine(repoRoot, "tests", "docker", "openssh", "sshd_config");
        Assert.True(File.Exists(sshdConfigPath), $"Missing Docker sshd_config at '{sshdConfigPath}'.");

        string content = File.ReadAllText(sshdConfigPath);
        Assert.Contains("AllowTcpForwarding yes", content, StringComparison.Ordinal);
        Assert.Contains("AllowAgentForwarding yes", content, StringComparison.Ordinal);
        Assert.Contains("X11Forwarding yes", content, StringComparison.Ordinal);
        Assert.Contains("KbdInteractiveAuthentication yes", content, StringComparison.Ordinal);
        Assert.Contains("Subsystem sftp", content, StringComparison.Ordinal);
    }
}
