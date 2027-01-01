using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class FolderEditorWindow : Window
{
    public FolderEditorWindow()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public FolderEditorWindow(FolderEditorViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public FolderEditorViewModel? ViewModel => DataContext as FolderEditorViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        FolderNameTextBox.Focus();
        FolderNameTextBox.SelectAll();
    }

    private void OnColorSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FolderColorOption option } && ViewModel is not null)
        {
            ViewModel.SelectPresetColor(option.Hex);
            FolderColorPickerButton.Flyout?.Hide();
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && ViewModel.TryValidateAndBuild(out SessionFolder? built) && built is not null)
        {
            Close(built);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
