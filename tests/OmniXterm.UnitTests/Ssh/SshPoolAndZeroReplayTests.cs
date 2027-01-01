using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Reconnect;
using Renci.SshNet;
using Renci.SshNet.Common;
using Xunit;

namespace OmniXterm.UnitTests.Ssh;

public sealed class SshPoolAndZeroReplayTests
{
    [Fact]
    public void SshReconnectPolicy_ExponentialBackoff_Grows_And_Caps_At_MaxDelay()
    {
        var policy = new SshReconnectPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(1), policy.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(2), policy.ComputeDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), policy.ComputeDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(8), policy.ComputeDelay(4));
        Assert.Equal(TimeSpan.FromSeconds(16), policy.ComputeDelay(5));
        Assert.Equal(TimeSpan.FromSeconds(30), policy.ComputeDelay(6));
        Assert.Equal(TimeSpan.FromSeconds(30), policy.ComputeDelay(12));
    }

    [Fact]
    public async Task SshConnectionPool_Rejects_Cyclic_And_Overly_Deep_ProxyJump_Chains()
    {
        await using var pool = new SshConnectionPool();
        var hopA = CreateOptions("bastion.internal", 22, "ops");
        var cyclicTarget = hopA with { JumpChain = [hopA] };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pool.AcquireLeaseAsync(
                cyclicTarget,
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null),
                null,
                forceNewConnection: false,
                CancellationToken.None));

        var deepHops = Enumerable.Range(1, 9)
            .Select(i => CreateOptions($"jump{i}.internal", 22, "ops"))
            .ToArray();
        var deepTarget = CreateOptions("final.internal", 22, "ops") with { JumpChain = deepHops };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pool.AcquireLeaseAsync(
                deepTarget,
                _ => Task.FromResult(HostKeyDecision.Reject),
                (_, _, _) => Task.FromResult<string?>(null),
                null,
                forceNewConnection: false,
                CancellationToken.None));
    }

    [Fact]
    public async Task SshNetTransport_ZeroReplay_Drops_Writes_While_Disconnected_And_Signals_HardDisconnect()
    {
        await using var pool = new SshConnectionPool();
        var policy = new SshReconnectPolicy(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), maxAttempts: 2);
        await using var transport = new SshNetTransport(pool, policy);

        var receivedOutput = new StringBuilder();
        string? hardDisconnectReason = null;
        var reconnectStates = new List<SshReconnectState>();

        transport.DataReceived += chunk => receivedOutput.Append(Encoding.UTF8.GetString(chunk.Span));
        transport.HardDisconnected += reason => hardDisconnectReason = reason;
        transport.ReconnectStateChanged += args => reconnectStates.Add(args.State);

        // Writes while disconnected MUST be discarded silently (never queued for replay).
        await transport.WriteAsync(Encoding.UTF8.GetBytes("rm -rf /should-never-replay\n"));
        Assert.False(transport.IsConnected);
        Assert.False(transport.IsRunning);

        // Trigger unexpected disconnect recovery.
        transport.HandleUnexpectedDisconnect("Simulated network drop");
        Assert.Equal("Simulated network drop", hardDisconnectReason);
        Assert.Contains("Connection lost (Simulated network drop)", receivedOutput.ToString(), StringComparison.Ordinal);
        Assert.Contains(SshReconnectState.Disconnected, reconnectStates);

        // Writes during reconnect MUST also be discarded immediately.
        await transport.WriteAsync(Encoding.UTF8.GetBytes("dangerous-command-during-reconnect\n"));

        await transport.CancelReconnectAsync();
        Assert.Contains(SshReconnectState.Canceled, reconnectStates);

        // Second unexpected disconnect MUST start a fresh reconnect cycle cleanly.
        int disconnectCountBefore = reconnectStates.Count(s => s == SshReconnectState.Disconnected);
        transport.HandleUnexpectedDisconnect("Second simulated network drop");
        Assert.Equal(disconnectCountBefore + 1, reconnectStates.Count(s => s == SshReconnectState.Disconnected));
        await transport.CancelReconnectAsync();
    }

    [Fact]
    public void SshAuthenticationBuilder_Falls_Back_Password_To_Single_EchoOff_KeyboardInteractive_Once()
    {
        int interactiveCalls = 0;
        SshConnectionOptions options = CreateOptions("srv.internal", 22, "ops") with
        {
            Password = "initial-password-test-only",
        };

        using SshAuthenticationBundle bundle = SshAuthenticationBuilder.Build(
            options,
            (title, prompt, isEchoed) =>
            {
                interactiveCalls++;
                return Task.FromResult<string?>($"2fa-code-{interactiveCalls}");
            },
            CancellationToken.None);

        KeyboardInteractiveAuthenticationMethod kbd = Assert.Single(
            bundle.Methods.OfType<KeyboardInteractiveAuthenticationMethod>());

        // Use reflection on the event delegate field to simulate server prompts deterministically.
        FieldInfo? eventField = typeof(KeyboardInteractiveAuthenticationMethod)
            .GetField("AuthenticationPrompt", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(eventField);
        var handler = (EventHandler<AuthenticationPromptEventArgs>?)eventField!.GetValue(kbd);
        Assert.NotNull(handler);

        // First single echo-off prompt -> automatically answered with supplied Password (no UI prompt).
        var firstPrompt = new AuthenticationPrompt(1, isEchoed: false, "Password: ");
        handler!(kbd, new AuthenticationPromptEventArgs("ops", string.Empty, "en-US", [firstPrompt]));
        Assert.Equal("initial-password-test-only", firstPrompt.Response);
        Assert.Equal(0, interactiveCalls);

        // Second single echo-off prompt (e.g., TOTP 2FA) -> invokes interactivePrompt callback!
        var totpPrompt = new AuthenticationPrompt(2, isEchoed: false, "Verification code: ");
        handler!(kbd, new AuthenticationPromptEventArgs("ops", "2FA Required", "en-US", [totpPrompt]));
        Assert.Equal("2fa-code-1", totpPrompt.Response);
        Assert.Equal(1, interactiveCalls);
    }

    [Fact]
    public void ProtocolsSsh_Assembly_Has_Zero_Avalonia_Or_PInvoke_Dependencies()
    {
        Assembly sshAssembly = typeof(SshNetTransport).Assembly;
        AssemblyName[] refs = sshAssembly.GetReferencedAssemblies();

        Assert.DoesNotContain(refs, r => r.Name?.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase) == true);

        foreach (Type type in sshAssembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Assert.Null(method.GetCustomAttribute<DllImportAttribute>());
                Assert.Null(method.GetCustomAttribute<LibraryImportAttribute>());
            }
        }
    }

    private static SshConnectionOptions CreateOptions(string host, int port, string user) => new(
        Host: host,
        Port: port,
        Username: user,
        Password: null,
        PrivateKeyBytes: null,
        PrivateKeyPassphrase: null,
        UseAgent: false,
        ForwardAgent: false,
        ForwardX11: false,
        X11Display: null,
        AllowLegacyCrypto: false,
        KeepAliveSeconds: 30);
}
