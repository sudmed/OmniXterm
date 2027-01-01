using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Security;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class KeePassImportDialog : Window
{
    public KeePassImportDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
    }

    public KeePassImportDialog(VaultModalViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public VaultModalViewModel? ViewModel => DataContext as VaultModalViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
    }

    private void OnToggleRevealClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleKeePassPasswordReveal();

    private void OnBrowseKeePassClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => PickFileAsync(
            "Select KeePass (.kdbx) Database",
            [new FilePickerFileType("KeePass Database (*.kdbx)") { Patterns = ["*.kdbx"] }],
            path => { if (ViewModel is not null) ViewModel.KeePassDatabasePath = path; }));

    private void OnBrowseKeyFileClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => PickFileAsync(
            "Select KeePass Key File",
            [FilePickerFileTypes.All],
            path => { if (ViewModel is not null) ViewModel.KeePassKeyFilePath = path; }));

    private void OnImportClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(async () =>
        {
            if (ViewModel is not null && await ViewModel.ImportKeePassAsync().ConfigureAwait(true))
            {
                Close(true);
            }
        });

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async Task PickFileAsync(
        string title,
        IReadOnlyList<FilePickerFileType> filters,
        Action<string> onSelected)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = filters,
            }).ConfigureAwait(true);

        string? localPath = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            onSelected(localPath);
        }
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"KeePassImportDialog action failed: {ex.Message}");
            if (ViewModel is not null)
            {
                ViewModel.ErrorMessage = $"KeePass import failed: {ex.Message}";
            }
        }
    }
}
