using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels.Protocols;

namespace OmniXterm.UI.Views.Dialogs;

public sealed partial class SshKeyManagerDialog : Window
{
    private const long MaxKeyFileBytes = 1024 * 1024;

    public SshKeyManagerDialog()
    {
        InitializeComponent();
        Win32ModalChrome.ConfigureModal(this, canResize: true);
    }

    public SshKeyManagerDialog(SshKeyManagerViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        DataContext = viewModel;
    }

    public SshKeyManagerViewModel? ViewModel => DataContext as SshKeyManagerViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = Win32ModalChrome.ApplyDarkTitleBar(this);
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.RefreshAgentIdentitiesAsync());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel?.Dispose();
        base.OnClosed(e);
    }

    private void OnGenerateKeyClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.GenerateKeyPair();

    private void OnCopyGeneratedPublicKeyClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => CopyTextAsync(ViewModel?.GeneratedPublicKey, "Public key copied to clipboard."));

    private void OnSaveGeneratedToDiskClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasGeneratedKey: true } vm)
        {
            _ = RunSafeAsync(() => SaveKeyToDiskAsync(
                vm.GeneratedPrivateKey,
                vm.GeneratedPublicKey,
                vm.GenerateOutputFormat));
        }
    }

    private void OnSaveGeneratedToVaultClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.SaveGeneratedKeyToVaultAsync());
        }
    }

    private void OnLoadInputKeyFileClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(LoadInputKeyFromDiskAsync);

    private void OnInspectInputKeyClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.InspectInputKey();

    private void OnConvertInputKeyClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ConvertInputKey();

    private void OnCopyConvertedKeyClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => CopyTextAsync(ViewModel?.ConvertedPrivateKey, "Converted key copied to clipboard."));

    private void OnSaveConvertedToDiskClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasConvertedKey: true } vm)
        {
            _ = RunSafeAsync(() => SaveKeyToDiskAsync(
                vm.ConvertedPrivateKey,
                vm.InspectedPublicKey,
                vm.TargetConvertFormat));
        }
    }

    private void OnSaveConvertedToVaultClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.SaveConvertedKeyToVaultAsync());
        }
    }

    private void OnAgentToggleClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.RefreshAgentIdentitiesAsync());
        }
    }

    private void OnRefreshAgentClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            _ = RunSafeAsync(() => vm.RefreshAgentIdentitiesAsync());
        }
    }

    private void OnCopySelectedAgentKeyClick(object? sender, RoutedEventArgs e) =>
        _ = RunSafeAsync(() => CopyTextAsync(
            ViewModel?.SelectedAgentIdentity?.AuthorizedKeyLine,
            "Agent identity public key copied to clipboard."));

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async Task LoadInputKeyFromDiskAsync()
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Select SSH Private Key",
                AllowMultiple = false,
            }).ConfigureAwait(true);

        if (files.Count == 0)
        {
            return;
        }

        StorageItemProperties props = await files[0].GetBasicPropertiesAsync().ConfigureAwait(true);
        if (props.Size is > (ulong)MaxKeyFileBytes)
        {
            ViewModel.ErrorMessage = $"Selected key file exceeds the maximum allowed size ({MaxKeyFileBytes / 1024} KiB).";
            return;
        }

        await using Stream stream = await files[0].OpenReadAsync().ConfigureAwait(true);
        byte[] buffer = await ReadCappedBytesAsync(stream, (int)MaxKeyFileBytes).ConfigureAwait(true);
        ViewModel.InputPrivateKeyText = Encoding.UTF8.GetString(buffer);
        ViewModel.StatusMessage = $"Loaded key file '{files[0].Name}'.";
    }

    private static async Task<byte[]> ReadCappedBytesAsync(Stream stream, int maxBytes)
    {
        using var ms = new MemoryStream();
        byte[] chunk = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk).ConfigureAwait(true);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Key file exceeds the maximum allowed size ({maxBytes / 1024} KiB).");
            }

            ms.Write(chunk, 0, read);
        }

        return ms.ToArray();
    }

    private async Task SaveKeyToDiskAsync(string privateKeyText, string? publicKeyLine, SshKeyFormat format)
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        string extension = format is SshKeyFormat.PuttyPpkV3 or SshKeyFormat.PuttyPpkV2 ? "ppk"
            : format is SshKeyFormat.Pkcs8Pem or SshKeyFormat.Sec1Pem ? "pem"
            : "key";

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                Title = "Save SSH Private Key",
                DefaultExtension = extension,
                SuggestedFileName = $"id_omnixterm.{extension}",
            }).ConfigureAwait(true);

        if (file is null)
        {
            return;
        }

        await using (Stream stream = await file.OpenWriteAsync().ConfigureAwait(true))
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            await writer.WriteAsync(privateKeyText).ConfigureAwait(true);
        }

        string? localPath = file.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            ViewModel.ProtectSavedPrivateKeyFile(localPath);
            if (!string.IsNullOrWhiteSpace(publicKeyLine))
            {
                await File.WriteAllTextAsync(localPath + ".pub", publicKeyLine + "\n", Encoding.UTF8).ConfigureAwait(true);
            }
        }

        ViewModel.StatusMessage = $"Saved private key to '{file.Name}'.";
    }

    private async Task CopyTextAsync(string? text, string status)
    {
        if (ViewModel is null || string.IsNullOrEmpty(text))
        {
            return;
        }

        if (Clipboard is not null)
        {
            await Clipboard.SetTextAsync(text).ConfigureAwait(true);
            ViewModel.StatusMessage = status;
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
            Debug.WriteLine($"SshKeyManagerDialog action failed: {ex.Message}");
            if (ViewModel is not null)
            {
                ViewModel.ErrorMessage = $"Action failed: {ex.Message}";
            }
        }
    }
}
