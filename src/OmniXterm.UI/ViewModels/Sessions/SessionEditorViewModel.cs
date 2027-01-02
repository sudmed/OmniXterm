using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.UI.ViewModels.Sessions;

public sealed record FolderChoice(string? Id, string DisplayPath);

public sealed partial class SessionEditorViewModel : ObservableObject
{
    private readonly SessionTreeSnapshot _snapshot;
    private readonly ISessionInheritanceResolver _inheritanceResolver;
    private readonly SessionDefinition? _existing;
    private readonly bool _isNew;
    private bool _suppressProtocolPortSync;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private ProtocolType _protocol = ProtocolType.Ssh;

    [ObservableProperty]
    private string _host = string.Empty;

    [ObservableProperty]
    private string _portText = "22";

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private FolderChoice? _selectedFolder;

    [ObservableProperty]
    private string _tagsText = string.Empty;

    [ObservableProperty]
    private string _colorHex = string.Empty;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _useSshAgent;

    [ObservableProperty]
    private bool _forwardSshAgent;

    [ObservableProperty]
    private bool _enableHostHealth;

    [ObservableProperty]
    private string _credentialRef = string.Empty;

    [ObservableProperty]
    private string? _selectedVaultRef;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    [ObservableProperty]
    private string _effectiveSummary = string.Empty;

    [ObservableProperty]
    private string _effectiveTagsPreview = string.Empty;

    [ObservableProperty]
    private bool _isProductionGuardActive;

    public SessionEditorViewModel(
        SessionTreeSnapshot snapshot,
        ISessionInheritanceResolver inheritanceResolver,
        SessionDefinition? existing = null,
        string? defaultFolderId = null,
        IReadOnlyList<SecretMetadata>? vaultSecrets = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(inheritanceResolver);

        _snapshot = snapshot;
        _inheritanceResolver = inheritanceResolver;
        _existing = existing;
        _isNew = existing is null;

        AvailableFolders = SessionEditorHelpers.BuildFolderChoices(snapshot.Folders);
        if (vaultSecrets is not null)
        {
            foreach (SecretMetadata secret in vaultSecrets)
            {
                AvailableVaultRefs.Add($"{CredentialSchemes.Vault}:{secret.Id}");
            }
        }

        _suppressProtocolPortSync = true;
        try
        {
            if (existing is not null)
            {
                PopulateFromExisting(existing);
            }
            else
            {
                SelectedFolder = FindFolderChoice(defaultFolderId) ?? AvailableFolders[0];
                PortText = QuickConnectParser.GetDefaultPort(Protocol).ToString(CultureInfo.InvariantCulture);
            }
        }
        finally
        {
            _suppressProtocolPortSync = false;
        }

        RefreshInheritancePreview();
    }

    public bool IsNew => _isNew;

    public string DialogTitle => _isNew ? "New Session" : $"Edit Session — {_existing!.Name}";

    public IReadOnlyList<ProtocolType> AvailableProtocols { get; } = Enum.GetValues<ProtocolType>();

    public IReadOnlyList<FolderChoice> AvailableFolders { get; }

    public ObservableCollection<string> AvailableVaultRefs { get; } = [];

    public bool HasVaultRefs => AvailableVaultRefs.Count > 0;

    public bool IsSshProtocol => Protocol == ProtocolType.Ssh;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public SessionDefinition? Result { get; private set; }

    public bool TryValidateAndBuild(out SessionDefinition? built)
    {
        built = null;
        ValidationError = string.Empty;

        string trimmedName = Name.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            ValidationError = "Session name is required.";
            return false;
        }

        string trimmedHost = Host.Trim();
        bool hostOptional = Protocol is ProtocolType.LocalShell or ProtocolType.Wsl or ProtocolType.Serial;
        if (!hostOptional && string.IsNullOrEmpty(trimmedHost))
        {
            ValidationError = $"Host is required for {Protocol} sessions.";
            return false;
        }

        if (!int.TryParse(PortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
            port < 0 || port > 65535)
        {
            ValidationError = "Port must be an integer between 0 and 65535.";
            return false;
        }

        string trimmedCredRef = CredentialRef.Trim();
        if (!SessionEditorHelpers.ValidateCredentialRef(trimmedCredRef, out string credError))
        {
            ValidationError = credError;
            return false;
        }

        string trimmedColor = ColorHex.Trim();
        if (!string.IsNullOrEmpty(trimmedColor) && !Avalonia.Media.Color.TryParse(trimmedColor, out _))
        {
            ValidationError = "Color must be a valid hex code such as #D32F2F.";
            return false;
        }

        built = BuildCandidateSession(trimmedName, trimmedHost, port, trimmedCredRef, trimmedColor);
        Result = built;
        return true;
    }

    partial void OnProtocolChanged(ProtocolType value)
    {
        if (!_suppressProtocolPortSync && _isNew)
        {
            PortText = QuickConnectParser.GetDefaultPort(value).ToString(CultureInfo.InvariantCulture);
        }

        OnPropertyChanged(nameof(IsSshProtocol));
        RefreshInheritancePreview();
    }

    partial void OnSelectedFolderChanged(FolderChoice? value) => RefreshInheritancePreview();

    partial void OnUsernameChanged(string value) => RefreshInheritancePreview();

    partial void OnCredentialRefChanged(string value) => RefreshInheritancePreview();

    partial void OnTagsTextChanged(string value) => RefreshInheritancePreview();

    partial void OnSelectedVaultRefChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            CredentialRef = value;
        }
    }

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));

    private void PopulateFromExisting(SessionDefinition existing)
    {
        Name = existing.Name;
        Protocol = existing.Protocol;
        Host = existing.Host;
        PortText = existing.Port.ToString(CultureInfo.InvariantCulture);
        Username = existing.Overrides?.Username ?? string.Empty;
        CredentialRef = existing.Overrides?.CredentialRef ?? string.Empty;
        TagsText = existing.Overrides?.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : string.Empty;
        IsFavorite = existing.IsFavorite;
        Notes = existing.Notes ?? string.Empty;
        if (existing.ProtocolOptions is not null)
        {
            if (existing.ProtocolOptions.TryGetValue("badge_color", out string? badgeColor))
            {
                ColorHex = badgeColor;
            }

            UseSshAgent = existing.ProtocolOptions.TryGetValue(ProtocolOptionKeys.UseAgent, out string? useAgentRaw)
                && bool.TryParse(useAgentRaw, out bool useAgent) && useAgent;
            ForwardSshAgent = existing.ProtocolOptions.TryGetValue(ProtocolOptionKeys.ForwardAgent, out string? fwdRaw)
                && bool.TryParse(fwdRaw, out bool fwd) && fwd;
            EnableHostHealth = existing.ProtocolOptions.TryGetValue(ProtocolOptionKeys.HostHealthMonitor, out string? healthRaw)
                && bool.TryParse(healthRaw, out bool health) && health;
        }

        SelectedFolder = FindFolderChoice(existing.FolderId) ?? AvailableFolders[0];
    }

    private SessionDefinition BuildCandidateSession(
        string trimmedName,
        string trimmedHost,
        int port,
        string trimmedCredRef,
        string trimmedColor)
    {
        string[] tags = SessionEditorHelpers.ParseTags(TagsText);
        SessionOverrides? existingOverrides = _existing?.Overrides;
        var overrides = new SessionOverrides(
            Username: string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
            CredentialRef: string.IsNullOrWhiteSpace(trimmedCredRef) ? null : trimmedCredRef,
            Proxy: existingOverrides?.Proxy,
            ThemeName: existingOverrides?.ThemeName,
            FontFamily: existingOverrides?.FontFamily,
            FontSize: existingOverrides?.FontSize,
            SftpAutoOpen: existingOverrides?.SftpAutoOpen,
            X11Forwarding: existingOverrides?.X11Forwarding,
            KeepAliveSeconds: existingOverrides?.KeepAliveSeconds,
            Tags: tags.Length > 0 ? tags : null,
            EnvironmentVariables: existingOverrides?.EnvironmentVariables);

        bool hasAnyOverride = overrides != new SessionOverrides();
        Dictionary<string, string>? protocolOptions = _existing?.ProtocolOptions is { Count: > 0 } existingOpts
            ? new Dictionary<string, string>(existingOpts, StringComparer.Ordinal)
            : null;
        if (!string.IsNullOrEmpty(trimmedColor))
        {
            protocolOptions ??= new Dictionary<string, string>(StringComparer.Ordinal);
            protocolOptions["badge_color"] = trimmedColor;
        }
        else
        {
            protocolOptions?.Remove("badge_color");
        }

        ApplyBoolProtocolOption(ref protocolOptions, ProtocolOptionKeys.UseAgent, Protocol == ProtocolType.Ssh && UseSshAgent);
        ApplyBoolProtocolOption(ref protocolOptions, ProtocolOptionKeys.ForwardAgent, Protocol == ProtocolType.Ssh && ForwardSshAgent);
        ApplyBoolProtocolOption(ref protocolOptions, ProtocolOptionKeys.HostHealthMonitor, Protocol == ProtocolType.Ssh && EnableHostHealth);

        return new SessionDefinition(
            Id: _existing?.Id ?? $"s-{Guid.NewGuid():N}"[..10],
            FolderId: SelectedFolder?.Id,
            Name: trimmedName,
            Protocol: Protocol,
            Host: trimmedHost,
            Port: port,
            Overrides: hasAnyOverride ? overrides : null,
            IsFavorite: IsFavorite,
            Notes: string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            ProtocolOptions: protocolOptions is { Count: > 0 } ? protocolOptions : null);
    }

    private void RefreshInheritancePreview()
    {
        int port = int.TryParse(PortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : 0;
        SessionDefinition previewSession = BuildCandidateSession(
            string.IsNullOrWhiteSpace(Name) ? "(Preview)" : Name.Trim(),
            Host.Trim(),
            port,
            CredentialRef.Trim(),
            ColorHex.Trim()) with
        { Id = "__preview__" };

        var previewSessions = new List<SessionDefinition>(_snapshot.Sessions.Count + 1);
        previewSessions.AddRange(_snapshot.Sessions);
        previewSessions.Add(previewSession);
        var previewSnapshot = _snapshot with { Sessions = previewSessions };

        EffectiveSession effective = _inheritanceResolver.ResolveEffective(previewSnapshot, previewSession.Id);
        string user = string.IsNullOrWhiteSpace(effective.Username) ? "(none)" : effective.Username;
        string cred = string.IsNullOrWhiteSpace(effective.CredentialRef) ? "(none)" : effective.CredentialRef;
        EffectiveSummary =
            $"User: {user} | Cred: {cred} | Theme: {effective.ThemeName} | Font: {effective.FontFamily} {effective.FontSize:0.#}pt | KeepAlive: {effective.KeepAliveSeconds}s | SFTP: {(effective.SftpAutoOpen ? "On" : "Off")} | X11: {(effective.X11Forwarding ? "On" : "Off")}";
        EffectiveTagsPreview = effective.Tags.Count > 0 ? string.Join(", ", effective.Tags) : "(none)";
        IsProductionGuardActive = !string.IsNullOrEmpty(
            SessionTreeProjectionBuilder.ResolveEnvironmentBadge(effective.Tags));
    }

    private FolderChoice? FindFolderChoice(string? folderId) =>
        string.IsNullOrWhiteSpace(folderId)
            ? AvailableFolders[0]
            : AvailableFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.Ordinal));

    private static void ApplyBoolProtocolOption(
        ref Dictionary<string, string>? options,
        string key,
        bool value)
    {
        if (value)
        {
            options ??= new Dictionary<string, string>(StringComparer.Ordinal);
            options[key] = "true";
        }
        else
        {
            options?.Remove(key);
        }
    }
}
