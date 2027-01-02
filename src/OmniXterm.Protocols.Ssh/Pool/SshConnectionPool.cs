using System.Collections.Concurrent;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Protocols.Ssh.Auth;
using OmniXterm.Protocols.Ssh.Crypto;
using OmniXterm.Protocols.Ssh.KnownHosts;
using OmniXterm.Protocols.Ssh.Transport;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.Pool;

public sealed class SshConnectionPool : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, PooledSshSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new(StringComparer.Ordinal);
    private readonly IProxyCommandTrustStore? _proxyCommandTrustStore;
    private readonly Func<ISshAgent?>? _sshAgentProvider;
    private readonly TimeSpan _connectTimeout;
    private int _disposed;

    public SshConnectionPool(
        IProxyCommandTrustStore? proxyCommandTrustStore = null,
        TimeSpan? connectTimeout = null,
        Func<ISshAgent?>? sshAgentProvider = null)
    {
        _proxyCommandTrustStore = proxyCommandTrustStore;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(30);
        _sshAgentProvider = sshAgentProvider;
    }

    internal ISshAgent? ResolveSshAgent() => _sshAgentProvider?.Invoke();

    public int ActiveSessionCount => _sessions.Count;

    public static string ComputeLeaseKey(SshConnectionOptions options) =>
        SshLeaseKeyBuilder.ComputeLeaseKey(options);

    internal async Task<SshSessionLease> AcquireLeaseAsync(
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        bool forceNewConnection,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);
        ArgumentNullException.ThrowIfNull(interactivePrompt);
        SshLeaseKeyBuilder.ValidateJumpChain(options);

        string leaseKey = ComputeLeaseKey(options);
        SemaphoreSlim gate = _keyLocks.GetOrAdd(leaseKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            if (!forceNewConnection && _sessions.TryGetValue(leaseKey, out PooledSshSession? existing))
            {
                if (existing.TryAddRef())
                {
                    return new SshSessionLease(existing, this);
                }

                _sessions.TryRemove(new KeyValuePair<string, PooledSshSession>(leaseKey, existing));
            }

            PooledSshSession created = await ConnectWithAuthFallbackAsync(
                leaseKey, options, hostKeyVerifier, interactivePrompt, proxyCommandConsentCallback, ct)
                .ConfigureAwait(false);

            created.TryAddRef();
            _sessions[leaseKey] = created;
            return new SshSessionLease(created, this);
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task ReleaseLeaseAsync(PooledSshSession session)
    {
        if (session.ReleaseRef() > 0)
        {
            return;
        }

        _sessions.TryRemove(new KeyValuePair<string, PooledSshSession>(session.LeaseKey, session));
        await session.DisposeAsync().ConfigureAwait(false);
    }

    internal void EvictDisconnected(PooledSshSession session) =>
        _sessions.TryRemove(new KeyValuePair<string, PooledSshSession>(session.LeaseKey, session));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        List<PooledSshSession> snapshot = _sessions.Values.ToList();
        _sessions.Clear();

        foreach (PooledSshSession session in snapshot)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        foreach (SemaphoreSlim gate in _keyLocks.Values)
        {
            gate.Dispose();
        }

        _keyLocks.Clear();
    }

    private async Task<PooledSshSession> ConnectWithAuthFallbackAsync(
        string leaseKey,
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        CancellationToken ct)
    {
        try
        {
            return await ConnectNewSessionAsync(
                leaseKey, options, hostKeyVerifier, interactivePrompt, proxyCommandConsentCallback, ct)
                .ConfigureAwait(false);
        }
        catch (SshAuthenticationException) when (options.Password is null)
        {
            string? promptedPassword = await interactivePrompt(
                $"SSH Authentication ({options.Username}@{options.Host})",
                $"Password for {options.Username}@{options.Host}:",
                false).ConfigureAwait(false);

            if (promptedPassword is null)
            {
                throw new OperationCanceledException("SSH password authentication was cancelled by user.");
            }

            SshConnectionOptions retryOptions = options with { Password = promptedPassword };
            return await ConnectNewSessionAsync(
                leaseKey, retryOptions, hostKeyVerifier, interactivePrompt, proxyCommandConsentCallback, ct)
                .ConfigureAwait(false);
        }
    }

    private async Task<PooledSshSession> ConnectNewSessionAsync(
        string leaseKey,
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        CancellationToken ct)
    {
        SshSessionLease? parentJumpLease = null;
        IAsyncDisposable? transportBridge = null;
        SshAuthenticationBundle? authBundle = null;
        SshClient? client = null;

        try
        {
            (SshConnectionOptions effectiveHopOptions, parentJumpLease) = await ResolveHopOptionsAsync(
                options, hostKeyVerifier, interactivePrompt, proxyCommandConsentCallback, ct).ConfigureAwait(false);

            authBundle = SshAuthenticationBuilder.Build(
                effectiveHopOptions,
                interactivePrompt,
                ct,
                ResolveSshAgent());
            ConnectionInfo connInfo = BuildConnectionInfo(effectiveHopOptions, authBundle.Methods);
            (client, transportBridge) = await CreateConfiguredClientAsync(
                connInfo, effectiveHopOptions, parentJumpLease, proxyCommandConsentCallback, ct).ConfigureAwait(false);

            SshHostKeyVerifierAdapter.Attach(client, effectiveHopOptions, hostKeyVerifier, ct);
            await client.ConnectAsync(ct).ConfigureAwait(false);

            if (effectiveHopOptions.KeepAliveSeconds > 0)
            {
                client.KeepAliveInterval = TimeSpan.FromSeconds(effectiveHopOptions.KeepAliveSeconds);
            }

            return new PooledSshSession(leaseKey, client, authBundle, transportBridge, parentJumpLease);
        }
        catch
        {
            await CleanupFailedConnectAsync(client, authBundle, transportBridge, parentJumpLease).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<(SshConnectionOptions EffectiveOptions, SshSessionLease? ParentLease)> ResolveHopOptionsAsync(
        SshConnectionOptions options,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        CancellationToken ct)
    {
        if (options.JumpChain is not { Count: > 0 } jumps)
        {
            return (options, null);
        }

        SshSessionLease parentLease = await AcquireJumpChainLeaseAsync(
            jumps,
            options.NetworkProxy,
            options.KnownHostsPath,
            hostKeyVerifier,
            interactivePrompt,
            proxyCommandConsentCallback,
            ct).ConfigureAwait(false);

        return (options with { JumpChain = null, NetworkProxy = null, ProxyCommand = null }, parentLease);
    }

    private static async Task CleanupFailedConnectAsync(
        SshClient? client,
        SshAuthenticationBundle? authBundle,
        IAsyncDisposable? transportBridge,
        SshSessionLease? parentJumpLease)
    {
        client?.Dispose();
        authBundle?.Dispose();
        if (transportBridge is not null)
        {
            await transportBridge.DisposeAsync().ConfigureAwait(false);
        }

        if (parentJumpLease is not null)
        {
            await parentJumpLease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<SshSessionLease> AcquireJumpChainLeaseAsync(
        IReadOnlyList<SshConnectionOptions> jumps,
        SshProxyOptions? firstHopProxy,
        string? defaultKnownHostsPath,
        Func<HostKeyChallenge, Task<HostKeyDecision>> hostKeyVerifier,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        CancellationToken ct)
    {
        SshConnectionOptions lastHop = jumps[^1];
        IReadOnlyList<SshConnectionOptions>? preceding = jumps.Count > 1
            ? jumps.Take(jumps.Count - 1).ToArray()
            : null;

        SshProxyOptions? hopProxy = preceding is null ? (lastHop.NetworkProxy ?? firstHopProxy) : firstHopProxy;
        SshConnectionOptions hopOptions = lastHop with
        {
            JumpChain = preceding,
            NetworkProxy = hopProxy,
            KnownHostsPath = lastHop.KnownHostsPath ?? defaultKnownHostsPath,
        };

        return await AcquireLeaseAsync(
            hopOptions,
            hostKeyVerifier,
            interactivePrompt,
            proxyCommandConsentCallback,
            forceNewConnection: false,
            ct).ConfigureAwait(false);
    }

    private ConnectionInfo BuildConnectionInfo(
        SshConnectionOptions options,
        IReadOnlyList<AuthenticationMethod> methods)
    {
        int port = options.Port > 0 ? options.Port : 22;
        var connInfo = new ConnectionInfo(options.Host, port, options.Username, methods.ToArray())
        {
            Timeout = _connectTimeout,
            RetryAttempts = 1,
        };

        SshCryptoPolicy.Apply(connInfo, options.AllowLegacyCrypto);
        return connInfo;
    }

    private async Task<(SshClient Client, IAsyncDisposable? Bridge)> CreateConfiguredClientAsync(
        ConnectionInfo connInfo,
        SshConnectionOptions options,
        SshSessionLease? parentJumpLease,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        CancellationToken ct)
    {
        int targetPort = options.Port > 0 ? options.Port : 22;

        if (parentJumpLease is not null)
        {
            return await CreateJumpHopClientAsync(connInfo, options.Host, targetPort, parentJumpLease, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(options.ProxyCommand))
        {
            ProxyCommandSession proxyCmd = await ProxyCommandSession.StartAsync(
                options.ProxyCommand, options.Host, targetPort, options.Username,
                _proxyCommandTrustStore, proxyCommandConsentCallback, ct).ConfigureAwait(false);
            SshClient cmdClient = SshNetInteropBridge.CreateSshClientWithConnector(connInfo, _ => Task.FromResult(proxyCmd.ClientSocket));
            return (cmdClient, proxyCmd);
        }

        if (options.NetworkProxy is { Type: not SshProxyType.None } proxy)
        {
            SshClient proxyClient = SshNetInteropBridge.CreateSshClientWithConnector(
                connInfo,
                token => SshProxyConnector.ConnectThroughProxyAsync(proxy, options.Host, targetPort, _connectTimeout, token));
            return (proxyClient, null);
        }

        return (new SshClient(connInfo), null);
    }

    private static async Task<(SshClient Client, IAsyncDisposable Bridge)> CreateJumpHopClientAsync(
        ConnectionInfo connInfo,
        string host,
        int targetPort,
        SshSessionLease parentJumpLease,
        CancellationToken ct)
    {
        Stream directStream = await parentJumpLease.Session
            .OpenDirectTcpipStreamAsync(host, targetPort, ct)
            .ConfigureAwait(false);
        SocketPairStreamBridge bridge;
        try
        {
            bridge = await SocketPairStreamBridge
                .CreateAsync(directStream, disposeStream: true, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            await directStream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        SshClient jumpClient = SshNetInteropBridge.CreateSshClientWithConnector(
            connInfo,
            _ => Task.FromResult(bridge.ClientSocket));
        return (jumpClient, bridge);
    }
}
