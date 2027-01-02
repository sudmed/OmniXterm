using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using OmniXterm.Protocols.Ssh.Pool;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SshKeyAndAgentDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class SshKeyAndAgentDockerIntegrationTests
{
    [Fact]
    public async Task SshKeyService_Generated_Ed25519_And_Converted_PpkV3_Keys_Authenticate_Against_Docker_OpenSsh()
    {
        string tempDir = CreateTempDir("keygen-docker");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        string keyTag = $"ox-m302-key-{Guid.NewGuid():N}";
        string remotePubPath = $"/tmp/{keyTag}.pub";
        const string passphrase = "m302-docker-passphrase";

        ISshKeyService keyService = new SshKeyService();
        using GeneratedKeyPair generated = keyService.Generate(SshKeyAlgorithm.Ed25519, keyTag, passphrase);
        byte[] convertedKeyBytes = ConvertViaPkcs8AndPpkV3ToOpenSsh(keyService, generated, passphrase);

        try
        {
            await BootstrapAuthorizedKeyAndVerifyRemoteFingerprintAsync(
                knownHostsPath,
                generated.PublicKeyAuthorizedLine,
                generated.Sha256Fingerprint,
                remotePubPath);

            try
            {
                await AssertDirectKeyAuthSucceedsAsync(knownHostsPath, generated.PrivateKeyBytes.ToArray(), passphrase);
                await AssertDirectKeyAuthSucceedsAsync(knownHostsPath, convertedKeyBytes, passphrase: null);
            }
            finally
            {
                await CleanupAuthorizedKeyAsync(knownHostsPath, keyTag, remotePubPath);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task BuiltInVaultSshAgent_Authenticates_To_Docker_OpenSsh_With_Fresh_Ed25519_Key_And_Blocks_When_Locked()
    {
        string tempDir = CreateTempDir("agent-docker");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");
        string keyTag = $"ox-m302-agent-{Guid.NewGuid():N}";
        string remotePubPath = $"/tmp/{keyTag}.pub";

        ISshKeyService keyService = new SshKeyService();
        using GeneratedKeyPair generated = keyService.Generate(SshKeyAlgorithm.Ed25519, keyTag, "agent-key-pass");
        using var vault = new InMemoryTestVaultService();
        await vault.CreateAsync("DockerTestVault!1".AsMemory());
        await using var builtInAgent = new BuiltInVaultSshAgent(vault);
        await builtInAgent.AddPrivateKeyAsync("docker-ed25519", "Docker Ed25519", generated.PrivateKeyBytes.ToArray(), "agent-key-pass");
        Assert.Single(await builtInAgent.ListIdentitiesAsync(), id => id.Sha256Fingerprint == generated.Sha256Fingerprint);

        try
        {
            await BootstrapAuthorizedKeyAndVerifyRemoteFingerprintAsync(
                knownHostsPath,
                generated.PublicKeyAuthorizedLine,
                generated.Sha256Fingerprint,
                remotePubPath);

            try
            {
                SshConnectionOptions agentOptions = CreateKeyOrAgentOptions(knownHostsPath, null, null, useAgent: true);
                await AssertAgentAuthSucceedsAsync(builtInAgent, agentOptions);
                await AssertLockedVaultBlocksAgentAuthAsync(vault, builtInAgent, agentOptions);
            }
            finally
            {
                await CleanupAuthorizedKeyAsync(knownHostsPath, keyTag, remotePubPath);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static byte[] ConvertViaPkcs8AndPpkV3ToOpenSsh(
        ISshKeyService keyService,
        GeneratedKeyPair generated,
        string passphrase)
    {
        string pkcs8Enc = keyService.ConvertPrivateKey(generated.PrivateKeyBytes, passphrase, SshKeyFormat.Pkcs8Pem, "p8-pass");
        string ppkV3Enc = keyService.ConvertPrivateKey(Encoding.UTF8.GetBytes(pkcs8Enc), "p8-pass", SshKeyFormat.PuttyPpkV3, "ppk-pass");
        string convertedOpenSsh = keyService.ConvertPrivateKey(Encoding.UTF8.GetBytes(ppkV3Enc), "ppk-pass", SshKeyFormat.OpenSsh, null);
        byte[] convertedBytes = Encoding.UTF8.GetBytes(convertedOpenSsh);
        Assert.Equal(generated.Sha256Fingerprint, keyService.InspectPrivateKey(convertedBytes, null).Sha256Fingerprint);
        return convertedBytes;
    }

    private static async Task AssertDirectKeyAuthSucceedsAsync(
        string knownHostsPath,
        byte[] privateKeyBytes,
        string? passphrase)
    {
        await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
        await using var transport = new SshNetTransport(pool);
        SshConnectionOptions options = CreateKeyOrAgentOptions(knownHostsPath, privateKeyBytes, passphrase, useAgent: false);

        await transport.ConnectAsync(
            options,
            _ => Task.FromResult(HostKeyDecision.AcceptOnce),
            (_, _, _) => Task.FromResult<string?>(null));

        SshExecResult res = await transport.ExecuteCommandAsync("whoami && hostname", TimeSpan.FromSeconds(10));
        Assert.Equal(0, res.ExitCode);
        Assert.Contains(TestUsername, res.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("openssh-target", res.StandardOutput, StringComparison.Ordinal);
    }

    private static async Task AssertAgentAuthSucceedsAsync(ISshAgent agent, SshConnectionOptions agentOptions)
    {
        await using var pool = new SshConnectionPool(
            connectTimeout: TimeSpan.FromSeconds(15),
            sshAgentProvider: () => agent);
        await using var transport = new SshNetTransport(pool);

        await transport.ConnectAsync(
            agentOptions,
            _ => Task.FromResult(HostKeyDecision.AcceptOnce),
            (_, _, _) => Task.FromResult<string?>(null));

        SshExecResult res = await transport.ExecuteCommandAsync("whoami && hostname", TimeSpan.FromSeconds(10));
        Assert.Equal(0, res.ExitCode);
        Assert.Contains(TestUsername, res.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("openssh-target", res.StandardOutput, StringComparison.Ordinal);
    }

    private static async Task AssertLockedVaultBlocksAgentAuthAsync(
        InMemoryTestVaultService vault,
        ISshAgent agent,
        SshConnectionOptions agentOptions)
    {
        vault.Lock();
        Assert.False(agent.IsAvailable);

        await using var lockedPool = new SshConnectionPool(
            connectTimeout: TimeSpan.FromSeconds(10),
            sshAgentProvider: () => agent);
        await using var lockedTransport = new SshNetTransport(lockedPool);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            lockedTransport.ConnectAsync(
                agentOptions,
                _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                (_, _, _) => Task.FromResult<string?>(null)));
        Assert.False(lockedTransport.IsConnected);
    }
}
