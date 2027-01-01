using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class SessionEditorWindow : Window
{
    public SessionEditorWindow()
    {
        InitializeComponent();
    }

    public SessionEditorWindow(SessionEditorViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public SessionEditorViewModel? ViewModel => DataContext as SessionEditorViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        _ = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, true);
        SessionNameTextBox.Focus();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && ViewModel.TryValidateAndBuild(out SessionDefinition? built) && built is not null)
        {
            Close(built);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
