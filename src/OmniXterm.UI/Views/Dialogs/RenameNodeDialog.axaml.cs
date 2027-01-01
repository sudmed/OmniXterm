using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class RenameNodeDialog : Window
{
    public RenameNodeDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public RenameNodeDialog(RenameNodeViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public RenameNodeViewModel? ViewModel => DataContext as RenameNodeViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        RenameTextBox.Focus();
        RenameTextBox.SelectAll();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && ViewModel.TryValidate(out string name))
        {
            Close(name);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
