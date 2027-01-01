using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Protocols;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class ProxyCommandConsentDialog : Window
{
    public ProxyCommandConsentDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public ProxyCommandConsentDialog(ProxyCommandConsentViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public ProxyCommandConsentViewModel? ViewModel => DataContext as ProxyCommandConsentViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        DenyProxyCommandButton.Focus();
    }

    private void OnDenyClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnTrustClick(object? sender, RoutedEventArgs e) => Close(true);
}
