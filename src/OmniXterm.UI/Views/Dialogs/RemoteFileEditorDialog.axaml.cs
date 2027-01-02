using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class RemoteFileEditorDialog : Window
{
    private bool _cleanupStarted;

    public RemoteFileEditorDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: true);
        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
    }

    public RemoteFileEditorDialog(RemoteFileEditorViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public RemoteFileEditorViewModel? ViewModel => DataContext as RemoteFileEditorViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        EditorTextBox.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        TriggerCleanup();
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = SaveSafeAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => _ = SaveSafeAsync();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async Task SaveSafeAsync()
    {
        if (ViewModel is null)
        {
            return;
        }

        try
        {
            _ = await ViewModel.SaveAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Remote editor save error: {ex.Message}");
        }
    }

    private void TriggerCleanup()
    {
        if (_cleanupStarted || ViewModel is null)
        {
            return;
        }

        _cleanupStarted = true;
        _ = DisposeViewModelSafelyAsync(ViewModel);
    }

    private static async Task DisposeViewModelSafelyAsync(RemoteFileEditorViewModel vm)
    {
        try
        {
            await vm.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Remote editor cleanup error: {ex.Message}");
        }
    }
}
