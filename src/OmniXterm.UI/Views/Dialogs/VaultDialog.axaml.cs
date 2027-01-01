using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Security;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class VaultDialog : Window
{
    public VaultDialog()
    {
        InitializeComponent();
    }

    public VaultDialog(VaultModalViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public VaultModalViewModel? ViewModel => DataContext as VaultModalViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        nint hwnd = TryGetPlatformHandle()?.Handle ?? nint.Zero;
        _ = Win32DwmInterop.TryApplyDarkTitleBar(hwnd, true);

        if (ViewModel is not null)
        {
            _ = RunSafeAsync(() => ViewModel.InitializeAsync());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.Dispose();
        base.OnClosed(e);
    }

    private void OnCreateVaultClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.CreateVaultAsync());

    private void OnUnlockVaultClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.UnlockVaultAsync());

    private void OnQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.TryQuickUnlockAsync());

    private void OnLockVaultClick(object? sender, RoutedEventArgs e) => ViewModel?.LockVault();

    private void OnSaveSecretClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.SaveSecretAsync());

    private void OnDeleteSecretClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.DeleteSelectedSecretAsync());

    private void OnEnableQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.SetQuickUnlockAsync(enable: true));

    private void OnDisableQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.SetQuickUnlockAsync(enable: false));

    private void OnRotatePasswordClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.RotateMasterPasswordAsync());

    private void OnImportKeePassClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.ImportKeePassAsync());

    private void OnBrowseKeePassClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => PickFileAsync(
            "Select KeePassXC (.kdbx) Database",
            [new FilePickerFileType("KeePass Database (*.kdbx)") { Patterns = ["*.kdbx"] }],
            path => { if (ViewModel is not null) ViewModel.KeePassDatabasePath = path; }));

    private void OnBrowseKeyFileClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => PickFileAsync(
            "Select KeePass Key File",
            [FilePickerFileTypes.All],
            path => { if (ViewModel is not null) ViewModel.KeePassKeyFilePath = path; }));

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void RunViewModelAction(Func<VaultModalViewModel, Task> action)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => action(vm));
        }
    }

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
            Debug.WriteLine($"VaultDialog action failed: {ex.Message}");
            if (ViewModel is not null)
            {
                ViewModel.ErrorMessage = $"Action failed: {ex.Message}";
            }
        }
    }
}
