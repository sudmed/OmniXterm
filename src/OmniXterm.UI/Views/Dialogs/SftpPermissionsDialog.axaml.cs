using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class SftpPermissionsDialog : Window
{
    public SftpPermissionsDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public SftpPermissionsDialog(SftpPermissionsViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public SftpPermissionsViewModel? ViewModel => DataContext as SftpPermissionsViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        OctalModeTextBox.Focus();
        OctalModeTextBox.SelectAll();
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && ViewModel.TryBuildResult(out SftpPermissionsResult? result))
        {
            Close(result);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
