using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Security;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class VaultDialog : Window
{
    public VaultDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: false);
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
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);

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

    private void OnNewCredentialClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => OpenCredentialEditorAsync(existing: null));

    private void OnEditCredentialClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedSecret is { } selected)
        {
            _ = RunSafeAsync(() => OpenCredentialEditorAsync(selected));
        }
    }

    private void OnDeleteSecretClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.DeleteSelectedSecretAsync());

    private void OnDeleteSessionPasswordClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.DeleteSelectedSessionPasswordAsync());

    private void OnClearAllSessionPasswordsClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.ClearAllSessionPasswordsAsync());

    private void OnOpenKeePassImportClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(async () =>
            {
                var importDialog = new KeePassImportDialog(vm);
                _ = await importDialog.ShowDialog<bool>(this).ConfigureAwait(true);
            });
        }
    }

    private void OnEnableQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.SetQuickUnlockAsync(enable: true));

    private void OnDisableQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.SetQuickUnlockAsync(enable: false));

    private void OnRotatePasswordClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.RotateMasterPasswordAsync());

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async Task OpenCredentialEditorAsync(VaultSecretItemViewModel? existing)
    {
        if (ViewModel is null)
        {
            return;
        }

        var editorVm = new CredentialEditorViewModel(existing);
        var editorDialog = new CredentialEditorDialog(editorVm);
        CredentialEditorResult? result = await editorDialog.ShowDialog<CredentialEditorResult?>(this).ConfigureAwait(true);
        if (result is not null)
        {
            await ViewModel.SaveCredentialAsync(
                result.ExistingId,
                result.Name,
                result.Kind,
                result.Username,
                result.SecretValue).ConfigureAwait(true);
        }
    }

    private void RunViewModelAction(Func<VaultModalViewModel, Task> action)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => action(vm));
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
