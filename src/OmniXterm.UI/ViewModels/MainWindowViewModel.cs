using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private bool _disposed;

    [ObservableProperty]
    private string _title = AppMetadata.FormatWindowTitle();

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private bool _isDarkTitleBarEnabled = AppMetadata.DefaultChromeOptions.UseDarkTitleBar;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private bool _isSessionLoggingActive;

    [ObservableProperty]
    private string _sessionLoggingLabel = string.Empty;

    public MainWindowViewModel(SessionTreeViewModel? sessionTree = null)
    {
        SessionTree = sessionTree;
        if (SessionTree is not null)
        {
            SessionTree.StatusMessageChanged += OnSessionTreeStatusMessageChanged;
        }
    }

    public ThemeMode ThemeMode { get; } = AppMetadata.DefaultChromeOptions.Theme;

    public SessionRegistry Sessions { get; } = new();

    public SessionTreeViewModel? SessionTree { get; }

    public string SidebarToggleLabel => IsSidebarCollapsed ? "▶ Sessions" : "◀ Sessions";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (SessionTree is not null)
        {
            SessionTree.StatusMessageChanged -= OnSessionTreeStatusMessageChanged;
            SessionTree.Dispose();
        }
    }

    partial void OnIsSidebarCollapsedChanged(bool value) =>
        OnPropertyChanged(nameof(SidebarToggleLabel));

    private void OnSessionTreeStatusMessageChanged(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusText = message;
        }
    }
}
