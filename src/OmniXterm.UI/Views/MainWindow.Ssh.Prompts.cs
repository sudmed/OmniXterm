using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.Views.Dialogs;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private Task<HostKeyDecision> PromptHostKeyOnUiThreadAsync(HostKeyChallenge challenge)
    {
        if (IsClosingOrClosed || _lifetimeCts.IsCancellationRequested)
        {
            return Task.FromResult(HostKeyDecision.Reject);
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (IsClosingOrClosed)
            {
                return HostKeyDecision.Reject;
            }

            var vm = new HostKeyVerificationViewModel(challenge);
            var dialog = new HostKeyVerificationDialog(vm);
            HostKeyDecision decision = await dialog.ShowDialog<HostKeyDecision>(this).ConfigureAwait(true);
            return challenge.IsKeyMismatch ? HostKeyDecision.Reject : decision;
        });
    }

    private Task<string?> PromptSshAuthOnUiThreadAsync(
        SessionDefinition session,
        EffectiveSession effective,
        string endpoint,
        string title,
        string promptText,
        bool isEchoed)
    {
        if (IsClosingOrClosed || _lifetimeCts.IsCancellationRequested)
        {
            return Task.FromResult<string?>(null);
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (IsClosingOrClosed)
            {
                return null;
            }

            bool canSaveToVault = _compositionRoot?.VaultService is { IsUnlocked: true };
            var vm = new SshAuthPromptViewModel(title, promptText, isEchoed, canSaveToVault, endpoint);
            var dialog = new SshAuthPromptDialog(vm);
            SshAuthPromptResult? result = await dialog.ShowDialog<SshAuthPromptResult?>(this).ConfigureAwait(true);
            if (result is null)
            {
                return null;
            }

            if (result.SaveToVault && !string.IsNullOrEmpty(result.Response))
            {
                await TrySavePasswordToVaultAsync(session, effective, result.Response).ConfigureAwait(true);
            }

            return result.Response;
        });
    }

    private Task<bool> PromptProxyCommandConsentOnUiThreadAsync(SshProxyCommandConsentChallenge challenge)
    {
        if (IsClosingOrClosed || _lifetimeCts.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (IsClosingOrClosed)
            {
                return false;
            }

            var vm = new ProxyCommandConsentViewModel(challenge);
            var dialog = new ProxyCommandConsentDialog(vm);
            return await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        });
    }

    private Task<bool> PromptAgentSignConfirmOnUiThreadAsync(SshAgentSignRequest request)
    {
        if (IsClosingOrClosed || _lifetimeCts.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (IsClosingOrClosed)
            {
                return false;
            }

            string fingerprint = _compositionRoot is not null
                ? _compositionRoot.SshKeyService.ComputeSha256Fingerprint(request.PublicKeyBlob.Span)
                : "(unknown)";
            var vm = new AgentSignConfirmViewModel(request, fingerprint);
            var dialog = new AgentSignConfirmDialog(vm);
            return await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        });
    }

    private async Task TrySavePasswordToVaultAsync(
        SessionDefinition session,
        EffectiveSession effective,
        string password)
    {
        if (_compositionRoot?.VaultService is not { IsUnlocked: true } vault)
        {
            return;
        }

        string effectiveUser = !string.IsNullOrWhiteSpace(effective.Username)
            ? effective.Username.Trim()
            : Environment.UserName;
        int port = effective.Port > 0 ? effective.Port : 22;
        string secretId = BuildVaultSshSecretId(effectiveUser, effective.Host, port);
        string secretName = $"SSH {effectiveUser}@{effective.Name}";
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            await vault.SetSecretAsync(
                secretId,
                secretName,
                SecretKind.Password,
                effectiveUser,
                bytes,
                _lifetimeCts.Token).ConfigureAwait(true);
            _compositionRoot.SecretRedactor.RegisterSecret(password);

            if (!session.IsReadOnly
                && !session.Id.StartsWith("quick-", StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(session.Overrides?.CredentialRef)
                && DataContext is MainWindowViewModel { SessionTree: { } tree })
            {
                SessionOverrides updatedOverrides = (session.Overrides ?? new SessionOverrides()) with
                {
                    CredentialRef = $"{CredentialSchemes.Vault}:{secretId}",
                };
                await tree.SaveSessionAsync(session with { Overrides = updatedOverrides }, isNew: false)
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed saving SSH password to Vault: {ex.Message}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static string BuildVaultSshSecretId(string username, string host, int port) =>
        $"ssh-{SanitizeSecretKeyPart(username)}-{SanitizeSecretKeyPart(host)}-{port}";

    private static string SanitizeSecretKeyPart(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value.Trim().ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "default";
    }
}
