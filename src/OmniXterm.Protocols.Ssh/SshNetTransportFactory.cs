using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Reconnect;

namespace OmniXterm.Protocols.Ssh;

public sealed class SshNetTransportFactory : ISshTransportFactory
{
    private readonly SshConnectionPool _connectionPool;
    private readonly SshReconnectPolicy? _reconnectPolicy;
    private readonly Func<SshAgentSignRequest, Task<bool>>? _defaultAgentConfirmationCallback;

    public SshNetTransportFactory(
        SshConnectionPool connectionPool,
        SshReconnectPolicy? reconnectPolicy = null,
        Func<SshAgentSignRequest, Task<bool>>? defaultAgentConfirmationCallback = null)
    {
        ArgumentNullException.ThrowIfNull(connectionPool);
        _connectionPool = connectionPool;
        _reconnectPolicy = reconnectPolicy;
        _defaultAgentConfirmationCallback = defaultAgentConfirmationCallback;
    }

    public ISshTransport Create(
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
    {
        return new SshNetTransport(
            _connectionPool,
            _reconnectPolicy,
            proxyCommandConsentCallback,
            _defaultAgentConfirmationCallback);
    }

    public ISshTransport Create(
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback,
        Func<SshAgentSignRequest, Task<bool>>? agentConfirmationCallback)
    {
        return new SshNetTransport(
            _connectionPool,
            _reconnectPolicy,
            proxyCommandConsentCallback,
            agentConfirmationCallback ?? _defaultAgentConfirmationCallback);
    }
}
