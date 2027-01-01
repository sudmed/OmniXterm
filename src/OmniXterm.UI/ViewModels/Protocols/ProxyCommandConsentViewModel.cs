using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed partial class ProxyCommandConsentViewModel : ObservableObject
{
    public ProxyCommandConsentViewModel(SshProxyCommandConsentChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        Challenge = challenge;
    }

    public SshProxyCommandConsentChallenge Challenge { get; }

    public string DialogTitle => "Approve OpenSSH ProxyCommand";

    public string HostLabel => string.IsNullOrWhiteSpace(Challenge.HostAlias)
        ? "(unspecified host)"
        : Challenge.HostAlias;

    public string CommandTemplate => Challenge.CommandTemplate;

    public string Sha256Hash => Challenge.Sha256Hash;

    public string WarningText =>
        "This SSH session requests executing a local ProxyCommand on your machine. Only approve commands you recognize and trust. Approval is bound to the exact SHA-256 hash in local-trust.json.";
}
