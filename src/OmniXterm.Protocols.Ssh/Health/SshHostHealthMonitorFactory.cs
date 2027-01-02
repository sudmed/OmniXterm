using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Ssh.Health;

public sealed class SshHostHealthMonitorFactory : IHostHealthMonitorFactory
{
    private readonly IPolicyService? _policyService;
    private readonly TimeProvider? _timeProvider;

    public SshHostHealthMonitorFactory(
        IPolicyService? policyService = null,
        TimeProvider? timeProvider = null)
    {
        _policyService = policyService;
        _timeProvider = timeProvider;
    }

    public IHostHealthMonitor Create(
        string sessionId,
        string hostDisplayName,
        ISshTransport transport,
        IReadOnlyList<string>? tags = null) =>
        new SshHostHealthMonitor(
            sessionId,
            hostDisplayName,
            transport,
            _policyService,
            tags,
            _timeProvider);
}
