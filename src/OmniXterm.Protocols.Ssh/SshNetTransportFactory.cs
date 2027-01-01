using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Reconnect;

namespace OmniXterm.Protocols.Ssh;

public sealed class SshNetTransportFactory : ISshTransportFactory
{
    private readonly SshConnectionPool _connectionPool;
    private readonly SshReconnectPolicy? _reconnectPolicy;

    public SshNetTransportFactory(
        SshConnectionPool connectionPool,
        SshReconnectPolicy? reconnectPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(connectionPool);
        _connectionPool = connectionPool;
        _reconnectPolicy = reconnectPolicy;
    }

    public ISshTransport Create(
        Func<SshProxyCommandConsentChallenge, Task<bool>>? proxyCommandConsentCallback = null)
    {
        return new SshNetTransport(
            _connectionPool,
            _reconnectPolicy,
            proxyCommandConsentCallback);
    }
}
