using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Security;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class CredentialEditorDialog : Window
{
    public CredentialEditorDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public CredentialEditorDialog(CredentialEditorViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public CredentialEditorViewModel? ViewModel => DataContext as CredentialEditorViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        CredentialNameTextBox.Focus();
        CredentialNameTextBox.SelectAll();
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.ClearSensitiveInputs();
        base.OnClosed(e);
    }

    private void OnToggleRevealClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleRevealPassword();

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && ViewModel.TryValidateAndBuild(out CredentialEditorResult? built) && built is not null)
        {
            Close(built);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
