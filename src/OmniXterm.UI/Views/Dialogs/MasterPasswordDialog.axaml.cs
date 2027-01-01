using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Security;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class MasterPasswordDialog : Window
{
    public MasterPasswordDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public MasterPasswordDialog(MasterPasswordDialogViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public MasterPasswordDialogViewModel? ViewModel => DataContext as MasterPasswordDialogViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);

        if (ViewModel?.IsChangeMode == true)
        {
            CurrentMasterPasswordBox.Focus();
        }
        else
        {
            NewMasterPasswordBox.Focus();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.ClearSensitiveInputs();
        base.OnClosed(e);
    }

    private void OnToggleRevealClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleRevealPassword();

    private void OnSubmitClick(object? sender, RoutedEventArgs e) =>
        _ = RunSubmitAsync();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async Task RunSubmitAsync()
    {
        if (ViewModel is null)
        {
            return;
        }

        try
        {
            if (await ViewModel.SubmitAsync().ConfigureAwait(true))
            {
                Close(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MasterPasswordDialog submit failed: {ex.Message}");
            ViewModel.ValidationError = $"Action failed: {ex.Message}";
        }
    }
}
