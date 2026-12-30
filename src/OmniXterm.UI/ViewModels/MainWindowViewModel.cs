using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts;
using OmniXterm.Core;

namespace OmniXterm.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _title = AppMetadata.FormatWindowTitle();

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private bool _isDarkTitleBarEnabled = AppMetadata.DefaultChromeOptions.UseDarkTitleBar;

    public ThemeMode ThemeMode { get; } = AppMetadata.DefaultChromeOptions.Theme;

    public SessionRegistry Sessions { get; } = new();
}
