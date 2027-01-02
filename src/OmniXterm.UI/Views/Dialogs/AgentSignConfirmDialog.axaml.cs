using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Protocols;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class AgentSignConfirmDialog : Window
{
    public AgentSignConfirmDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public AgentSignConfirmDialog(AgentSignConfirmViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
    }

    private void OnAllowClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnDenyClick(object? sender, RoutedEventArgs e) => Close(false);
}
