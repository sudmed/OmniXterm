using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts;
using OmniXterm.Core;
using OmniXterm.UI.ViewModels.Health;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;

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
    private bool _isSftpPanelActive;

    [ObservableProperty]
    private bool _autoOpenSftpOnSshConnect = true;

    [ObservableProperty]
    private bool _isHomeViewVisible;

    [ObservableProperty]
    private bool _isSessionLoggingActive;

    [ObservableProperty]
    private string _sessionLoggingLabel = string.Empty;

    public MainWindowViewModel(
        SessionTreeViewModel? sessionTree = null,
        SftpBrowserViewModel? sftpBrowser = null,
        HostHealthBarViewModel? hostHealthBar = null)
    {
        SessionTree = sessionTree;
        SftpBrowser = sftpBrowser;
        HostHealthBar = hostHealthBar ?? new HostHealthBarViewModel();
        if (SessionTree is not null)
        {
            SessionTree.StatusMessageChanged += OnSessionTreeStatusMessageChanged;
            SessionTree.PropertyChanged += OnSessionTreePropertyChanged;
        }
    }

    public ThemeMode ThemeMode { get; } = AppMetadata.DefaultChromeOptions.Theme;

    public SessionRegistry Sessions { get; } = new();

    public SessionTreeViewModel? SessionTree { get; }

    public SftpBrowserViewModel? SftpBrowser { get; }

    public HostHealthBarViewModel HostHealthBar { get; }

    public bool IsHostHealthPolicyAllowed => !HostHealthBar.IsPolicyDisabled;

    public string SidebarToggleLabel => IsSidebarCollapsed
        ? (IsSftpPanelActive ? "▶ SFTP" : "▶ Sessions")
        : (IsSftpPanelActive ? "◀ SFTP" : "◀ Sessions");

    public bool IsSessionTreeVisible => !IsSftpPanelActive;

    public bool IsSessionsActivityActive => !IsSftpPanelActive && (SessionTree is null || SessionTree.IsAllMode);

    public bool IsFavoritesActivityActive => !IsSftpPanelActive && SessionTree is { IsFavoritesMode: true };

    public bool IsSftpActivityActive => IsSftpPanelActive;

    public void RefreshActivityRailState()
    {
        OnPropertyChanged(nameof(IsSessionTreeVisible));
        OnPropertyChanged(nameof(IsSessionsActivityActive));
        OnPropertyChanged(nameof(IsFavoritesActivityActive));
        OnPropertyChanged(nameof(IsSftpActivityActive));
        OnPropertyChanged(nameof(SidebarToggleLabel));
    }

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
            SessionTree.PropertyChanged -= OnSessionTreePropertyChanged;
            SessionTree.Dispose();
        }

        SftpBrowser?.Dispose();
    }

    partial void OnIsSidebarCollapsedChanged(bool value) =>
        OnPropertyChanged(nameof(SidebarToggleLabel));

    partial void OnIsSftpPanelActiveChanged(bool value) =>
        RefreshActivityRailState();

    private void OnSessionTreeStatusMessageChanged(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusText = message;
        }
    }

    private void OnSessionTreePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionTreeViewModel.FilterMode)
            or nameof(SessionTreeViewModel.IsAllMode)
            or nameof(SessionTreeViewModel.IsFavoritesMode))
        {
            RefreshActivityRailState();
        }
    }
}
