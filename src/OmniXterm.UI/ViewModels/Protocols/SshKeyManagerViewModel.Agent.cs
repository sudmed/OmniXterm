using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed partial class SshKeyManagerViewModel
{
    [ObservableProperty]
    private bool _isOpenSshAgentAvailable;

    [ObservableProperty]
    private bool _isOpenSshAgentEnabled;

    [ObservableProperty]
    private bool _isPageantAvailable;

    [ObservableProperty]
    private bool _isPageantEnabled;

    [ObservableProperty]
    private bool _isBuiltInVaultAgentAvailable;

    [ObservableProperty]
    private bool _isBuiltInVaultAgentEnabled;

    [ObservableProperty]
    private bool _requireForwardingConfirmation;

    [ObservableProperty]
    private SshAgentIdentityItemViewModel? _selectedAgentIdentity;

    public ObservableCollection<SshAgentIdentityItemViewModel> AgentIdentities { get; } = [];

    public bool HasNoAgentIdentities => AgentIdentities.Count == 0;

    public bool HasSelectedAgentIdentity => SelectedAgentIdentity is not null;

    public string OpenSshStatusText => IsOpenSshAgentAvailable ? "Windows OpenSSH Agent (Running)" : "Windows OpenSSH Agent (Unavailable)";

    public string PageantStatusText => IsPageantAvailable ? "PuTTY Pageant (Running)" : "PuTTY Pageant (Not detected)";

    public string BuiltInVaultAgentStatusText => IsBuiltInVaultAgentAvailable
        ? "Built-in Vault Agent (Unlocked)"
        : "Built-in Vault Agent (Vault Locked)";

    public async Task RefreshAgentIdentitiesAsync(CancellationToken ct = default)
    {
        RefreshAgentAvailabilityFlags();
        IsBusy = true;
        try
        {
            IReadOnlyList<SshAgentIdentity> identities = await _agentBridge.ListIdentitiesAsync(ct).ConfigureAwait(true);
            AgentIdentities.Clear();
            foreach (SshAgentIdentity id in identities)
            {
                string authLine = FormatAuthorizedLine(id);
                AgentIdentities.Add(new SshAgentIdentityItemViewModel(
                    id.SourceKind,
                    FormatSourceLabel(id.SourceKind),
                    id.Algorithm,
                    id.Sha256Fingerprint,
                    string.IsNullOrWhiteSpace(id.Comment) ? "(no comment)" : id.Comment,
                    authLine));
            }

            OnPropertyChanged(nameof(HasNoAgentIdentities));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to query SSH agents: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnIsOpenSshAgentEnabledChanged(bool value) =>
        _agentBridge.SetAgentEnabled(SshAgentKind.WindowsOpenSshPipe, value);

    partial void OnIsPageantEnabledChanged(bool value) =>
        _agentBridge.SetAgentEnabled(SshAgentKind.Pageant, value);

    partial void OnIsBuiltInVaultAgentEnabledChanged(bool value) =>
        _agentBridge.SetAgentEnabled(SshAgentKind.BuiltInVault, value);

    partial void OnRequireForwardingConfirmationChanged(bool value)
    {
        _agentBridge.RequireForwardingConfirmation = value;
        _vaultAgent.RequireForwardingConfirmation = value;
    }

    partial void OnIsOpenSshAgentAvailableChanged(bool value) => OnPropertyChanged(nameof(OpenSshStatusText));

    partial void OnIsPageantAvailableChanged(bool value) => OnPropertyChanged(nameof(PageantStatusText));

    partial void OnIsBuiltInVaultAgentAvailableChanged(bool value) => OnPropertyChanged(nameof(BuiltInVaultAgentStatusText));

    partial void OnSelectedAgentIdentityChanged(SshAgentIdentityItemViewModel? value) =>
        OnPropertyChanged(nameof(HasSelectedAgentIdentity));

    private void InitializeAgentState()
    {
        IsOpenSshAgentEnabled = _agentBridge.IsAgentEnabled(SshAgentKind.WindowsOpenSshPipe);
        IsPageantEnabled = _agentBridge.IsAgentEnabled(SshAgentKind.Pageant);
        IsBuiltInVaultAgentEnabled = _agentBridge.IsAgentEnabled(SshAgentKind.BuiltInVault);
        RequireForwardingConfirmation = _agentBridge.RequireForwardingConfirmation;
        RefreshAgentAvailabilityFlags();
    }

    private void RefreshAgentAvailabilityFlags()
    {
        IsOpenSshAgentAvailable = _agentBridge.IsAgentAvailable(SshAgentKind.WindowsOpenSshPipe);
        IsPageantAvailable = _agentBridge.IsAgentAvailable(SshAgentKind.Pageant);
        IsBuiltInVaultAgentAvailable = _agentBridge.IsAgentAvailable(SshAgentKind.BuiltInVault);
    }

    private static string FormatSourceLabel(SshAgentKind kind) => kind switch
    {
        SshAgentKind.WindowsOpenSshPipe => "OpenSSH",
        SshAgentKind.Pageant => "Pageant",
        SshAgentKind.BuiltInVault => "Vault",
        _ => kind.ToString(),
    };

    public void ProtectSavedPrivateKeyFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _aclProtector?.ProtectFile(filePath);
    }

    private void OnVaultLockStateChanged(bool _)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyVaultLockStateChanged();
            return;
        }

        Dispatcher.UIThread.Post(ApplyVaultLockStateChanged);
    }

    private void ApplyVaultLockStateChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        OnPropertyChanged(nameof(IsVaultUnlocked));
        OnPropertyChanged(nameof(CanSaveGeneratedToVault));
        OnPropertyChanged(nameof(CanSaveConvertedToVault));
        RefreshAgentAvailabilityFlags();
    }

    private static string FormatAuthorizedLine(SshAgentIdentity id)
    {
        string b64 = Convert.ToBase64String(id.PublicKeyBlob.Span);
        return string.IsNullOrWhiteSpace(id.Comment)
            ? $"{id.Algorithm} {b64}"
            : $"{id.Algorithm} {b64} {id.Comment}";
    }
}
