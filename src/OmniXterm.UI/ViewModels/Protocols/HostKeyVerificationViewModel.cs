using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed partial class HostKeyVerificationViewModel : ObservableObject
{
    public HostKeyVerificationViewModel(HostKeyChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        Challenge = challenge;
    }

    public HostKeyChallenge Challenge { get; }

    public bool IsKeyMismatch => Challenge.IsKeyMismatch;

    public bool CanAccept => !Challenge.IsKeyMismatch;

    public string DialogTitle => IsKeyMismatch
        ? "HOST KEY MISMATCH — Possible MITM Attack"
        : "Verify SSH Host Key";

    public string HeaderText => IsKeyMismatch
        ? "REMOTE HOST IDENTIFICATION HAS CHANGED!"
        : "Unknown SSH host key";

    public string DescriptionText => IsKeyMismatch
        ? $"The host key presented by '{Endpoint}' does NOT match the trusted key in known_hosts. Someone may be intercepting your connection (Man-in-the-Middle attack). Connection is blocked."
        : $"The authenticity of host '{Endpoint}' cannot be established. Verify the SHA-256 fingerprint before trusting this server.";

    public string Endpoint => Challenge.Port == 22
        ? Challenge.Host
        : $"{Challenge.Host}:{Challenge.Port}";

    public string Algorithm => Challenge.Algorithm;

    public string ReceivedFingerprint => Challenge.Sha256Fingerprint;

    public string ExpectedFingerprint => Challenge.ExpectedFingerprint ?? "(none)";
}
