using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class SftpCommanderWindow : Window
{
    public SftpCommanderWindow()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: true);
        CanMaximize = true;
        CanMinimize = true;

        LeftPaneView.PaneActivated += OnPaneActivated;
        RightPaneView.PaneActivated += OnPaneActivated;
        LeftPaneView.PaneItemDropped += OnPaneItemDropped;
        RightPaneView.PaneItemDropped += OnPaneItemDropped;
        LeftPaneView.ExternalFilesDropped += OnExternalFilesDropped;
        RightPaneView.ExternalFilesDropped += OnExternalFilesDropped;
        AddHandler(KeyDownEvent, OnCommanderKeyDown, RoutingStrategies.Tunnel);
    }

    public SftpCommanderWindow(SftpCommanderViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public SftpCommanderViewModel? ViewModel => DataContext as SftpCommanderViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        if (ViewModel is not null)
        {
            _ = InitializeSafeAsync(ViewModel);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        LeftPaneView.PaneActivated -= OnPaneActivated;
        RightPaneView.PaneActivated -= OnPaneActivated;
        LeftPaneView.PaneItemDropped -= OnPaneItemDropped;
        RightPaneView.PaneItemDropped -= OnPaneItemDropped;
        LeftPaneView.ExternalFilesDropped -= OnExternalFilesDropped;
        RightPaneView.ExternalFilesDropped -= OnExternalFilesDropped;
        ViewModel?.Dispose();
    }

    private void OnPaneActivated(SftpCommanderPaneViewModel pane) => ViewModel?.SetActivePane(pane);

    private void OnPaneItemDropped(
        SftpCommanderPaneViewModel source,
        SftpCommanderPaneViewModel target,
        SftpFileItemViewModel entry)
    {
        if (ViewModel is not null)
        {
            _ = RunActionSafeAsync(() => ViewModel.TransferEntryAsync(source, target, entry, isMove: false));
        }
    }

    private void OnExternalFilesDropped(SftpCommanderPaneViewModel target, IReadOnlyList<string> localPaths) =>
        ViewModel?.EnqueueExternalFilesDropIntoPane(target, localPaths);

    private void OnCommanderKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F5:
                e.Handled = true;
                _ = RunActionSafeAsync(() => ViewModel.CopySelectedAsync());
                break;
            case Key.F6:
                e.Handled = true;
                _ = RunActionSafeAsync(() => ViewModel.MoveSelectedAsync());
                break;
            case Key.F7:
                e.Handled = true;
                _ = RunActionSafeAsync(PromptCreateFolderAsync);
                break;
            case Key.F8:
                e.Handled = true;
                _ = RunActionSafeAsync(() => ViewModel.ActivePane.DeleteSelectedAsync());
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                ViewModel.SwitchActivePane();
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = RunActionSafeAsync(() => ViewModel.CopySelectedAsync());
        }
    }

    private void OnMoveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = RunActionSafeAsync(() => ViewModel.MoveSelectedAsync());
        }
    }

    private void OnMkdirClick(object? sender, RoutedEventArgs e) =>
        _ = RunActionSafeAsync(PromptCreateFolderAsync);

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = RunActionSafeAsync(() => ViewModel.ActivePane.DeleteSelectedAsync());
        }
    }

    private void OnSwitchPaneClick(object? sender, RoutedEventArgs e) => ViewModel?.SwitchActivePane();

    private async Task PromptCreateFolderAsync()
    {
        if (ViewModel is null)
        {
            return;
        }

        var vm = new RenameNodeViewModel("Folder", "new-folder");
        var dialog = new RenameNodeDialog(vm);
        string? name = await dialog.ShowDialog<string?>(this).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(name))
        {
            _ = await ViewModel.ActivePane.CreateFolderAsync(name).ConfigureAwait(true);
        }
    }

    private static async Task InitializeSafeAsync(SftpCommanderViewModel vm)
    {
        try
        {
            await vm.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Commander initialization error: {ex.Message}");
        }
    }

    private async Task RunActionSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Commander operation failed: {ex.Message}");
            if (ViewModel is not null)
            {
                ViewModel.StatusMessage = $"Operation failed: {ex.Message}";
            }
        }
    }
}
