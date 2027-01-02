using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Protocols;

public sealed record SshAuthPromptResult(string Response, bool SaveToVault);

public sealed partial class SshAuthPromptViewModel : ObservableObject
{
    [ObservableProperty]
    private string _response = string.Empty;

    [ObservableProperty]
    private bool _revealInput;

    [ObservableProperty]
    private bool _saveToVault;

    public SshAuthPromptViewModel(
        string title,
        string promptText,
        bool isEchoed,
        bool canSaveToVault,
        string? endpointLabel = null)
    {
        DialogTitle = string.IsNullOrWhiteSpace(title) ? "SSH Authentication" : title.Trim();
        PromptText = string.IsNullOrWhiteSpace(promptText) ? "Enter response:" : promptText.Trim();
        IsEchoed = isEchoed;
        CanSaveToVault = canSaveToVault && !isEchoed;
        EndpointLabel = endpointLabel ?? string.Empty;
        _revealInput = isEchoed;
    }

    public string DialogTitle { get; }

    public string PromptText { get; }

    public string EndpointLabel { get; }

    public bool HasEndpointLabel => !string.IsNullOrWhiteSpace(EndpointLabel);

    public bool IsEchoed { get; }

    public bool ShowRevealToggle => !IsEchoed;

    public bool CanSaveToVault { get; }

    public char PasswordMaskChar => (IsEchoed || RevealInput) ? '\0' : '•';

    public Geometry RevealIconGeometry => RevealInput ? VectorIcons.EyeClosed : VectorIcons.EyeOpen;

    public string RevealTooltip => RevealInput ? "Hide input" : "Show input";

    public void ToggleReveal() => RevealInput = !RevealInput;

    public SshAuthPromptResult BuildResult() => new(Response, CanSaveToVault && SaveToVault);

    public void ClearSensitiveInputs()
    {
        Response = string.Empty;
    }

    partial void OnRevealInputChanged(bool value)
    {
        OnPropertyChanged(nameof(PasswordMaskChar));
        OnPropertyChanged(nameof(RevealIconGeometry));
        OnPropertyChanged(nameof(RevealTooltip));
    }
}
