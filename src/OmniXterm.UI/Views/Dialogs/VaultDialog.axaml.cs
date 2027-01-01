using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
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
            _ = RunSafeAsync(async () =>
            {
                await ViewModel.InitializeAsync().ConfigureAwait(true);
                if (ViewModel.IsLockedMode)
                {
                    UnlockMasterPasswordBox.Focus();
                }
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.Dispose();
        base.OnClosed(e);
    }

    public bool TryFocusUnlockPrompt(string guidanceMessage)
    {
        if (ViewModel is null || !ViewModel.IsLockedMode)
        {
            return false;
        }

        ViewModel.ErrorMessage = string.Empty;
        ViewModel.StatusMessage = guidanceMessage;
        UnlockMasterPasswordBox.Focus();
        UnlockMasterPasswordBox.SelectAll();
        return true;
    }

    private void OnSetMasterPasswordClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => OpenMasterPasswordDialogAsync(isChangeMode: false));

    private void OnChangeMasterPasswordClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => OpenMasterPasswordDialogAsync(isChangeMode: true));

    private void OnUnlockPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            RunViewModelAction(vm => vm.UnlockVaultAsync());
        }
    }

    private void OnUnlockVaultClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.UnlockVaultAsync());

    private void OnQuickUnlockClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.TryQuickUnlockAsync());

    private void OnLockVaultClick(object? sender, RoutedEventArgs e) => ViewModel?.LockVault();

    private void OnQuickUnlockCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanToggleQuickUnlock: true } vm)
        {
            return;
        }

        bool enable = !vm.IsQuickUnlockEnabled;
        _ = RunSafeAsync(() => vm.SetQuickUnlockAsync(enable));
    }

    private void OnNewSessionPasswordClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(async () =>
        {
            if (await EnsureVaultUnlockedForActionAsync("Vault is locked. Enter your master password above to add a session password.").ConfigureAwait(true))
            {
                await OpenCredentialEditorAsync(existing: null).ConfigureAwait(true);
            }
        });

    private void OnEditSessionPasswordClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedSessionPassword is { } selected)
        {
            _ = RunSafeAsync(() => OpenCredentialEditorAsync(selected));
        }
    }

    private void OnSessionPasswordDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedSessionPassword is { } selected)
        {
            _ = RunSafeAsync(() => OpenCredentialEditorAsync(selected));
        }
    }

    private void OnDeleteSessionPasswordClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.DeleteSelectedSessionPasswordAsync());

    private void OnClearAllSessionPasswordsClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.ClearAllSessionPasswordsAsync());

    private void OnNewCredentialClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(async () =>
        {
            if (await EnsureVaultUnlockedForActionAsync("Vault is locked. Enter your master password above to add a credential.").ConfigureAwait(true))
            {
                await OpenCredentialEditorAsync(existing: null).ConfigureAwait(true);
            }
        });

    private void OnEditCredentialClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedSecret is { } selected)
        {
            _ = RunSafeAsync(() => OpenCredentialEditorAsync(selected));
        }
    }

    private void OnCredentialDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel?.SelectedSecret is { } selected)
        {
            _ = RunSafeAsync(() => OpenCredentialEditorAsync(selected));
        }
    }

    private void OnDeleteSecretClick(object? sender, RoutedEventArgs e) =>
        RunViewModelAction(vm => vm.DeleteSelectedSecretAsync());

    private void OnOpenKeePassImportClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(async () =>
        {
            if (ViewModel is not { } vm)
            {
                return;
            }

            if (await EnsureVaultUnlockedForActionAsync("Vault is locked. Enter your master password above before importing from KeePass.").ConfigureAwait(true))
            {
                var importDialog = new KeePassImportDialog(vm);
                _ = await importDialog.ShowDialog<bool>(this).ConfigureAwait(true);
            }
        });

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async Task<bool> EnsureVaultUnlockedForActionAsync(string lockedGuidance)
    {
        if (ViewModel is null)
        {
            return false;
        }

        if (ViewModel.IsUnlocked)
        {
            return true;
        }

        if (ViewModel.IsCreateMode)
        {
            bool created = await OpenMasterPasswordDialogAsync(isChangeMode: false).ConfigureAwait(true);
            if (!created)
            {
                ViewModel.ErrorMessage = string.Empty;
                ViewModel.StatusMessage = "Set a master password above to store credentials in the encrypted vault.";
                SetMasterPasswordButton.Focus();
            }

            return created && ViewModel.IsUnlocked;
        }

        _ = TryFocusUnlockPrompt(lockedGuidance);
        return false;
    }

    private async Task<bool> OpenMasterPasswordDialogAsync(bool isChangeMode)
    {
        if (ViewModel is null)
        {
            return false;
        }

        var dialogVm = new MasterPasswordDialogViewModel(ViewModel, isChangeMode);
        var dialog = new MasterPasswordDialog(dialogVm);
        return await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
    }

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
