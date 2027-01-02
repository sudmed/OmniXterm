using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Protocols;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class HostKeyVerificationDialog : Window
{
    public HostKeyVerificationDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public HostKeyVerificationDialog(HostKeyVerificationViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public HostKeyVerificationViewModel? ViewModel => DataContext as HostKeyVerificationViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        if (ViewModel?.IsKeyMismatch == true)
        {
            RejectHostKeyButton.Focus();
        }
        else
        {
            AcceptAndSaveHostKeyButton.Focus();
        }
    }

    private void OnRejectClick(object? sender, RoutedEventArgs e) => Close(HostKeyDecision.Reject);

    private void OnAcceptOnceClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.IsKeyMismatch == true)
        {
            Close(HostKeyDecision.Reject);
            return;
        }

        Close(HostKeyDecision.AcceptOnce);
    }

    private void OnAcceptAndSaveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.IsKeyMismatch == true)
        {
            Close(HostKeyDecision.Reject);
            return;
        }

        Close(HostKeyDecision.AcceptAndSave);
    }
}
