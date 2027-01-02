using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Protocols.Ssh.Agent;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed record SshAgentIdentityItemViewModel(
    SshAgentKind SourceKind,
    string SourceLabel,
    string Algorithm,
    string Sha256Fingerprint,
    string Comment,
    string AuthorizedKeyLine);

public sealed partial class SshKeyManagerViewModel : ObservableObject, IDisposable
{
    private readonly ISshKeyService _keyService;
    private readonly IVaultService _vaultService;
    private readonly CompositeSshAgent _agentBridge;
    private readonly BuiltInVaultSshAgent _vaultAgent;
    private readonly IUserOnlyPathAclProtector? _aclProtector;
    private int _disposed;

    [ObservableProperty]
    private SshKeyAlgorithm _selectedAlgorithm = SshKeyAlgorithm.Ed25519;

    [ObservableProperty]
    private SshKeyFormat _generateOutputFormat = SshKeyFormat.OpenSsh;

    [ObservableProperty]
    private string _keyComment = $"{Environment.UserName}@{Environment.MachineName}";

    [ObservableProperty]
    private string _generatePassphrase = string.Empty;

    [ObservableProperty]
    private string _vaultKeyName = string.Empty;

    [ObservableProperty]
    private string _generatedFingerprint = string.Empty;

    [ObservableProperty]
    private string _generatedPublicKey = string.Empty;

    [ObservableProperty]
    private string _generatedPrivateKey = string.Empty;

    [ObservableProperty]
    private string _inputPrivateKeyText = string.Empty;

    [ObservableProperty]
    private string _inputPassphrase = string.Empty;

    [ObservableProperty]
    private SshKeyFormat _targetConvertFormat = SshKeyFormat.PuttyPpkV3;

    [ObservableProperty]
    private string _outputPassphrase = string.Empty;

    [ObservableProperty]
    private string _inspectedSummary = string.Empty;

    [ObservableProperty]
    private string _inspectedFingerprint = string.Empty;

    [ObservableProperty]
    private string _inspectedPublicKey = string.Empty;

    [ObservableProperty]
    private string _convertedPrivateKey = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public SshKeyManagerViewModel(
        ISshKeyService keyService,
        IVaultService vaultService,
        CompositeSshAgent agentBridge,
        BuiltInVaultSshAgent vaultAgent,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        ArgumentNullException.ThrowIfNull(keyService);
        ArgumentNullException.ThrowIfNull(vaultService);
        ArgumentNullException.ThrowIfNull(agentBridge);
        ArgumentNullException.ThrowIfNull(vaultAgent);

        _keyService = keyService;
        _vaultService = vaultService;
        _agentBridge = agentBridge;
        _vaultAgent = vaultAgent;
        _aclProtector = aclProtector;

        _vaultService.LockStateChanged += OnVaultLockStateChanged;
        InitializeAgentState();
    }

    public IReadOnlyList<SshKeyAlgorithm> AvailableAlgorithms { get; } =
    [
        SshKeyAlgorithm.Ed25519,
        SshKeyAlgorithm.EcdsaP256,
        SshKeyAlgorithm.EcdsaP384,
        SshKeyAlgorithm.EcdsaP521,
        SshKeyAlgorithm.Rsa2048,
        SshKeyAlgorithm.Rsa4096,
    ];

    public IReadOnlyList<SshKeyFormat> AvailableFormats { get; } =
    [
        SshKeyFormat.OpenSsh,
        SshKeyFormat.Pkcs8Pem,
        SshKeyFormat.Sec1Pem,
        SshKeyFormat.PuttyPpkV3,
        SshKeyFormat.PuttyPpkV2,
    ];

    public bool IsVaultUnlocked => _vaultService.IsUnlocked;

    public bool HasGeneratedKey => !string.IsNullOrEmpty(GeneratedPrivateKey);

    public bool HasConvertedKey => !string.IsNullOrEmpty(ConvertedPrivateKey);

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool CanSaveGeneratedToVault => IsVaultUnlocked && HasGeneratedKey && !IsBusy;

    public bool CanSaveConvertedToVault => IsVaultUnlocked && HasConvertedKey && !IsBusy;

    public void GenerateKeyPair()
    {
        ClearMessages();
        try
        {
            string? comment = string.IsNullOrWhiteSpace(KeyComment) ? null : KeyComment.Trim();
            string? passphrase = string.IsNullOrEmpty(GeneratePassphrase) ? null : GeneratePassphrase;

            using GeneratedKeyPair pair = _keyService.Generate(SelectedAlgorithm, comment, passphrase);
            string formattedPrivate = GenerateOutputFormat == SshKeyFormat.OpenSsh
                ? Encoding.UTF8.GetString(pair.PrivateKeyBytes)
                : _keyService.ConvertPrivateKey(pair.PrivateKeyBytes, passphrase, GenerateOutputFormat, passphrase);

            GeneratedFingerprint = pair.Sha256Fingerprint;
            GeneratedPublicKey = pair.PublicKeyAuthorizedLine;
            GeneratedPrivateKey = formattedPrivate;
            if (string.IsNullOrWhiteSpace(VaultKeyName))
            {
                VaultKeyName = $"SSH {SelectedAlgorithm} ({comment ?? "key"})";
            }

            StatusMessage = $"Generated {SelectedAlgorithm} key ({GenerateOutputFormat}).";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Key generation failed: {ex.Message}";
        }
    }

    public async Task SaveGeneratedKeyToVaultAsync(CancellationToken ct = default)
    {
        await SaveKeyToVaultInternalAsync(
            GeneratedPrivateKey,
            string.IsNullOrEmpty(GeneratePassphrase) ? null : GeneratePassphrase,
            VaultKeyName,
            $"SSH {SelectedAlgorithm}",
            ct).ConfigureAwait(true);
    }

    public void InspectInputKey()
    {
        ClearMessages();
        if (string.IsNullOrWhiteSpace(InputPrivateKeyText))
        {
            ErrorMessage = "Paste or load a private key to inspect.";
            return;
        }

        byte[] inputBytes = Encoding.UTF8.GetBytes(InputPrivateKeyText);
        try
        {
            string? pass = string.IsNullOrEmpty(InputPassphrase) ? null : InputPassphrase;
            SshPublicKeyInfo info = _keyService.InspectPrivateKey(inputBytes, pass);
            InspectedFingerprint = info.Sha256Fingerprint;
            InspectedPublicKey = info.AuthorizedKeyLine;
            InspectedSummary = $"{info.Algorithm} ({info.KeyBits}-bit)"
                + (string.IsNullOrWhiteSpace(info.Comment) ? string.Empty : $" — {info.Comment}");
            StatusMessage = "Private key inspected successfully.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Inspect failed: {ex.Message}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
        }
    }

    public void ConvertInputKey()
    {
        ClearMessages();
        if (string.IsNullOrWhiteSpace(InputPrivateKeyText))
        {
            ErrorMessage = "Paste or load a private key to convert.";
            return;
        }

        byte[] inputBytes = Encoding.UTF8.GetBytes(InputPrivateKeyText);
        try
        {
            string? inPass = string.IsNullOrEmpty(InputPassphrase) ? null : InputPassphrase;
            string? outPass = string.IsNullOrEmpty(OutputPassphrase) ? null : OutputPassphrase;

            SshPublicKeyInfo info = _keyService.InspectPrivateKey(inputBytes, inPass);
            ConvertedPrivateKey = _keyService.ConvertPrivateKey(inputBytes, inPass, TargetConvertFormat, outPass);
            InspectedFingerprint = info.Sha256Fingerprint;
            InspectedPublicKey = info.AuthorizedKeyLine;
            InspectedSummary = $"{info.Algorithm} ({info.KeyBits}-bit)"
                + (string.IsNullOrWhiteSpace(info.Comment) ? string.Empty : $" — {info.Comment}");
            StatusMessage = $"Converted key to {TargetConvertFormat}.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Conversion failed: {ex.Message}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
        }
    }

    public async Task SaveConvertedKeyToVaultAsync(CancellationToken ct = default)
    {
        await SaveKeyToVaultInternalAsync(
            ConvertedPrivateKey,
            string.IsNullOrEmpty(OutputPassphrase) ? null : OutputPassphrase,
            VaultKeyName,
            $"SSH Key ({TargetConvertFormat})",
            ct).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _vaultService.LockStateChanged -= OnVaultLockStateChanged;
        GeneratePassphrase = string.Empty;
        GeneratedPrivateKey = string.Empty;
        InputPrivateKeyText = string.Empty;
        InputPassphrase = string.Empty;
        OutputPassphrase = string.Empty;
        ConvertedPrivateKey = string.Empty;
    }

    partial void OnGeneratedPrivateKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasGeneratedKey));
        OnPropertyChanged(nameof(CanSaveGeneratedToVault));
    }

    partial void OnConvertedPrivateKeyChanged(string value)
    {
        OnPropertyChanged(nameof(HasConvertedKey));
        OnPropertyChanged(nameof(CanSaveConvertedToVault));
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSaveGeneratedToVault));
        OnPropertyChanged(nameof(CanSaveConvertedToVault));
    }

    private async Task SaveKeyToVaultInternalAsync(
        string privateKeyText,
        string? passphrase,
        string preferredName,
        string fallbackName,
        CancellationToken ct)
    {
        ClearMessages();
        if (!_vaultService.IsUnlocked)
        {
            ErrorMessage = "Vault is locked. Unlock the Vault first to store SSH private keys.";
            return;
        }

        if (string.IsNullOrWhiteSpace(privateKeyText))
        {
            ErrorMessage = "No private key available to save.";
            return;
        }

        byte[] keyBytes = Encoding.UTF8.GetBytes(privateKeyText);
        IsBusy = true;
        try
        {
            string name = string.IsNullOrWhiteSpace(preferredName) ? fallbackName : preferredName.Trim();
            string id = $"sshkey-{Guid.NewGuid():N}"[..15];
            await _vaultAgent.AddPrivateKeyAsync(id, name, keyBytes, passphrase, ct).ConfigureAwait(true);
            StatusMessage = $"Saved '{name}' to Vault (vault:{id}) and Built-in SSH Agent.";
            await RefreshAgentIdentitiesAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to save key to Vault: {ex.Message}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            IsBusy = false;
        }
    }

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }
}
