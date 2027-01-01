using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.Contracts.Sessions;
using OmniXterm.Core.Import;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class ImportSessionsDialog : Window
{
    public ImportSessionsDialog()
    {
        InitializeComponent();
    }

    public ImportSessionsDialog(ImportSessionsViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public ImportSessionsViewModel? ViewModel => DataContext as ImportSessionsViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        _ = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, true);
    }

    private void OnBrowseFileClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(BrowseFileAsync);

    private void OnPreviewClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = RunSafeAsync(() => ViewModel.PreviewFileAsync());
        }
    }

    private void OnConfirmImportClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.LastImportResult is { } result)
        {
            Close(result);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private async Task BrowseFileAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Select Session File to Import",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("All Supported Session Files")
                    {
                        Patterns = ["*.mxtsessions", "*.reg", "*.rdp", "*.ini", "*.yml", "*.yaml", "*.csv", "*.json"],
                    },
                    new FilePickerFileType(MxtSessionsImporter.ImporterFormatName)
                    {
                        Patterns = ["*.mxtsessions"],
                    },
                    new FilePickerFileType("PuTTY Registry Export (*.reg)")
                    {
                        Patterns = ["*.reg"],
                    },
                    new FilePickerFileType("Windows RDP (*.rdp)")
                    {
                        Patterns = ["*.rdp"],
                    },
                    FilePickerFileTypes.All,
                ],
            }).ConfigureAwait(true);

        string? localPath = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath) && ViewModel is not null)
        {
            ViewModel.FilePath = localPath;
            await ViewModel.PreviewFileAsync().ConfigureAwait(true);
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
            Debug.WriteLine($"ImportSessionsDialog action failed: {ex.Message}");
            if (ViewModel is not null)
            {
                ViewModel.ErrorMessage = $"Import failed: {ex.Message}";
            }
        }
    }
}
