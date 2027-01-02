using System.Collections.Concurrent;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Transfers;

public sealed record RegisteredTransferSession(
    string SessionId,
    ISftpClient SftpClient,
    ISshTransport? SshTransport = null,
    RemoteHostEndpoint? Endpoint = null);

public sealed class TransferSessionRegistry
{
    private readonly ConcurrentDictionary<string, RegisteredTransferSession> _sessions = new(StringComparer.Ordinal);

    public int Count => _sessions.Count;

    public void Register(
        string sessionId,
        ISftpClient sftpClient,
        ISshTransport? sshTransport = null,
        RemoteHostEndpoint? endpoint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(sftpClient);

        _sessions[sessionId] = new RegisteredTransferSession(sessionId, sftpClient, sshTransport, endpoint);
    }

    public bool Unregister(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        return _sessions.TryRemove(sessionId, out _);
    }

    public bool TryGet(string sessionId, out RegisteredTransferSession? session)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            session = null;
            return false;
        }

        return _sessions.TryGetValue(sessionId, out session);
    }

    public RegisteredTransferSession GetRequired(string sessionId)
    {
        if (!TryGet(sessionId, out RegisteredTransferSession? session) || session is null)
        {
            throw new InvalidOperationException($"No active SFTP session registered for '{sessionId}'.");
        }

        return session;
    }
}
