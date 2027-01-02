using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Crypto;
using OmniXterm.Protocols.Ssh.KnownHosts;
using OmniXterm.Protocols.Ssh.Pool;
using Renci.SshNet;
using Xunit;
using static OmniXterm.IntegrationTests.Ssh.SftpScpDockerTestHelpers;

namespace OmniXterm.IntegrationTests.Ssh;

[Trait("Category", "Docker")]
public sealed class SshAuthAndMultiHopProxyJumpDockerTests
{
    [Fact]
    public async Task DirectSsh_Password_AutoFallsBack_To_SingleEchoOff_KeyboardInteractive_WithoutPromptingUser()
    {
        string tempDir = CreateTempDir("kbd-fallback");
        int interactivePromptCalls = 0;

        try
        {
            SshConnectionOptions options = CreatePasswordOptions(HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts"));
            using SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
                options,
                (_, _, _) =>
                {
                    Interlocked.Increment(ref interactivePromptCalls);
                    return Task.FromResult<string?>(null);
                },
                CancellationToken.None);

            // Simulate a PAM-only OpenSSH server where password auth is disabled and only keyboard-interactive is offered.
            KeyboardInteractiveAuthenticationMethod kbdMethod = Assert.Single(
                bundle.Methods.OfType<KeyboardInteractiveAuthenticationMethod>());

            using SshClient client = CreateKeyboardInteractiveOnlyClient(options, kbdMethod);
            await client.ConnectAsync(CancellationToken.None);
            Assert.True(client.IsConnected);
            Assert.Equal(0, Volatile.Read(ref interactivePromptCalls));

            using SshCommand cmd = client.CreateCommand("whoami && hostname");
            string output = cmd.Execute();
            Assert.Equal(0, cmd.ExitStatus);
            Assert.Contains(TestUsername, output, StringComparison.Ordinal);
            Assert.Contains("openssh-target", output, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task DirectSsh_KeyboardInteractive_PromptsUser_WhenNoPasswordProvided()
    {
        string tempDir = CreateTempDir("kbd-prompt");
        int promptCalls = 0;
        bool observedEcho = true;

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            await using var transport = new SshNetTransport(pool);

            SshConnectionOptions options = CreatePasswordOptions(HarnessHost, TargetSshPort, Path.Combine(tempDir, "known_hosts")) with
            {
                Password = null,
            };

            await transport.ConnectAsync(
                options,
                _ => Task.FromResult(HostKeyDecision.AcceptOnce),
                (_, _, isEchoed) =>
                {
                    Interlocked.Increment(ref promptCalls);
                    observedEcho = isEchoed;
                    return Task.FromResult<string?>(TestPassword);
                });

            Assert.True(transport.IsConnected);
            Assert.Equal(1, Volatile.Read(ref promptCalls));
            Assert.False(observedEcho);

            SshExecResult res = await transport.ExecuteCommandAsync("whoami", TimeSpan.FromSeconds(10));
            Assert.Equal(0, res.ExitCode);
            Assert.Equal(TestUsername, res.StandardOutput.Trim());
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task TwoHopProxyJump_ClientToHop1ToHop2ToTarget_MultiplexesAndTearsDownAllThreePoolLeases()
    {
        string tempDir = CreateTempDir("proxyjump-2hop");
        string knownHostsPath = Path.Combine(tempDir, "known_hosts");

        try
        {
            await using var pool = new SshConnectionPool(connectTimeout: TimeSpan.FromSeconds(15));
            var factory = new SshNetTransportFactory(pool);

            // 2-hop chain: Client -> 127.0.0.1:2222 (hop1) -> openssh-bastion:22 (hop2) -> openssh-target:22 (target).
            SshConnectionOptions target = CreatePasswordOptions("openssh-target", 22, knownHostsPath) with
            {
                JumpChain =
                [
                    CreatePasswordOptions(HarnessHost, TargetSshPort, knownHostsPath),
                    CreatePasswordOptions("openssh-bastion", 22, knownHostsPath),
                ],
            };

            var verifiedHosts = new List<(string Host, int Port)>();
            await using var transport = Assert.IsAssignableFrom<ISshMultiplexedTransport>(factory.Create());
            await transport.ConnectAsync(
                target,
                challenge => { verifiedHosts.Add((challenge.Host, challenge.Port)); return Task.FromResult(HostKeyDecision.AcceptAndSave); },
                (_, _, _) => Task.FromResult<string?>(null));

            Assert.True(transport.IsConnected);
            Assert.Equal(3, pool.ActiveSessionCount);
            Assert.Contains(verifiedHosts, h => h.Host == HarnessHost && h.Port == TargetSshPort);
            Assert.Contains(verifiedHosts, h => h.Host == "openssh-bastion" && h.Port == 22);
            Assert.Contains(verifiedHosts, h => h.Host == "openssh-target" && h.Port == 22);

            SshExecResult hostRes = await transport.ExecuteCommandAsync("hostname", TimeSpan.FromSeconds(10));
            Assert.Equal(0, hostRes.ExitCode);
            Assert.Equal("openssh-target", hostRes.StandardOutput.Trim());

            ShellProbeSession shell = await StartInteractiveShellAsync(transport);
            TimeSpan elapsed = await shell.SendEchoAndMeasureAsync("TWOHOP_PROXYJUMP_OK", TimeSpan.FromSeconds(10));
            Assert.True(elapsed < TimeSpan.FromSeconds(5));

            await transport.DisposeAsync();
            Assert.Equal(0, pool.ActiveSessionCount);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static SshClient CreateKeyboardInteractiveOnlyClient(
        SshConnectionOptions options,
        KeyboardInteractiveAuthenticationMethod kbdMethod)
    {
        var connInfo = new ConnectionInfo(HarnessHost, TargetSshPort, TestUsername, kbdMethod)
        {
            Timeout = TimeSpan.FromSeconds(15),
            RetryAttempts = 1,
        };
        SshCryptoPolicy.Apply(connInfo, allowLegacyCrypto: false);

        var client = new SshClient(connInfo);
        SshHostKeyVerifierAdapter.Attach(
            client,
            options,
            _ => Task.FromResult(HostKeyDecision.AcceptOnce),
            CancellationToken.None);
        return client;
    }
}
