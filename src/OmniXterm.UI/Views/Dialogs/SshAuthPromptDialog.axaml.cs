using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Protocols;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class SshAuthPromptDialog : Window
{
    public SshAuthPromptDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public SshAuthPromptDialog(SshAuthPromptViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public SshAuthPromptViewModel? ViewModel => DataContext as SshAuthPromptViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        SshAuthResponseBox.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.ClearSensitiveInputs();
        base.OnClosed(e);
    }

    private void OnToggleRevealClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleReveal();

    private void OnSubmitClick(object? sender, RoutedEventArgs e)
    {
        SshAuthPromptResult? result = ViewModel?.BuildResult();
        Close(result);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
