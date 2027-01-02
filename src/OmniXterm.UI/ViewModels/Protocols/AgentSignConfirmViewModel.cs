using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed class AgentSignConfirmViewModel
{
    public AgentSignConfirmViewModel(SshAgentSignRequest request, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostSummary = string.IsNullOrWhiteSpace(request.TargetHost)
            ? "Remote host: (unknown forwarded peer)"
            : $"Remote host: {request.TargetHost}";
        KeyFingerprint = $"Key Fingerprint: {fingerprint}";
    }

    public string HostSummary { get; }

    public string KeyFingerprint { get; }
}
