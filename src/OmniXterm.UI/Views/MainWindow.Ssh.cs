using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Protocols;
using OmniXterm.UI.ViewModels.Sessions;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private readonly ConcurrentDictionary<int, Task> _pendingSshLaunches = new();
    private int _sshLaunchSequence;

    internal bool HasPendingSshLaunches => !_pendingSshLaunches.IsEmpty;

    public Task LaunchSshSessionAsync(SessionDefinition session, EffectiveSession effective)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(effective);

        string envBadge = SessionTreeProjectionBuilder.ResolveEnvironmentBadge(effective.Tags);
        string guardPrefix = string.IsNullOrEmpty(envBadge) ? string.Empty : $"[{envBadge} GUARD] ";
        string userPrefix = string.IsNullOrWhiteSpace(effective.Username) ? string.Empty : $"{effective.Username}@";
        int port = effective.Port > 0 ? effective.Port : 22;
        string endpoint = $"{userPrefix}{effective.Host}:{port}";

        SetHomeViewVisible(false);
        string tabTitle = string.IsNullOrWhiteSpace(effective.Name) ? endpoint : effective.Name;
        WorkspaceTab tab = WorkspaceHost.CreateRemoteTab(tabTitle, select: true);
        TerminalHostView? host = tab.ActiveTerminalHost;

        SetStatus($"{guardPrefix}Connecting '{effective.Name}' ({effective.Protocol} -> {endpoint})...");
        if (host is null || _compositionRoot is null)
        {
            return Task.CompletedTask;
        }

        FeedTerminalBanner(host, $"\x1b[36m[OmniXterm] Connecting to {endpoint}...\x1b[0m\r\n");
        return TrackSshLaunch(ConnectSshIntoHostAsync(session, effective, host, guardPrefix, endpoint));
    }

    internal async Task WaitForPendingSshLaunchesAsync()
    {
        Task[] pending = _pendingSshLaunches.Values.ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(pending).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring pending SSH launch error during window shutdown: {ex.Message}");
        }
    }

    private Task TrackSshLaunch(Task launchTask)
    {
        int id = Interlocked.Increment(ref _sshLaunchSequence);
        _pendingSshLaunches[id] = launchTask;
        _ = launchTask.ContinueWith(
            _ => _pendingSshLaunches.TryRemove(id, out Task? _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return launchTask;
    }

    private async Task ConnectSshIntoHostAsync(
        SessionDefinition session,
        EffectiveSession effective,
        TerminalHostView host,
        string guardPrefix,
        string endpoint)
    {
        CancellationToken ct = _lifetimeCts.Token;
        ISshTransport? transport = null;

        try
        {
            transport = await EstablishSshTransportAsync(session, effective, endpoint, ct).ConfigureAwait(true);
            if (IsClosingOrClosed || ct.IsCancellationRequested)
            {
                await DisposeTransportSafelyAsync(transport).ConfigureAwait(true);
                return;
            }

            transport.ConnectionStateChanged += (connected, reason) =>
                OnSshTransportStateChanged(effective.Name, guardPrefix, endpoint, connected, reason);

            ISshTransport attachedTransport = transport;
            await host.SessionController.AttachAndStartAsync(attachedTransport, ct).ConfigureAwait(true);
            transport = null; // Ownership transferred to TerminalSessionController.

            host.TerminalControl.Focus();
            SetStatus($"{guardPrefix}Connected SSH '{effective.Name}' ({endpoint}).");
            await RegisterConnectedSshSessionAsync(host, attachedTransport, effective).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            await DisposeTransportSafelyAsync(transport).ConfigureAwait(true);
            ReportSshFailureOnUiThread(
                host,
                "\r\n\x1b[33m[OmniXterm] SSH connection cancelled.\x1b[0m\r\n",
                $"{guardPrefix}SSH connection to {endpoint} cancelled.");
        }
        catch (Exception ex)
        {
            await DisposeTransportSafelyAsync(transport).ConfigureAwait(true);
            Debug.WriteLine($"SSH connection to '{endpoint}' failed: {ex.Message}");
            ReportSshFailureOnUiThread(
                host,
                $"\r\n\x1b[31m[OmniXterm] SSH connection failed: {ex.Message}\x1b[0m\r\n",
                $"{guardPrefix}SSH connection to {endpoint} failed: {ex.Message}");
        }
    }

    private async Task<ISshTransport> EstablishSshTransportAsync(
        SessionDefinition session,
        EffectiveSession effective,
        string endpoint,
        CancellationToken ct)
    {
        SessionTreeSnapshot? userSnapshot = DataContext is MainWindowViewModel { SessionTree: { } tree }
            ? tree.PersistedSnapshot
            : null;
        OpenSshConfigSnapshot? openSshSnapshot = _compositionRoot!.OpenSshConfigWatcher.Current;

        using ResolvedSshLaunchBundle resolved = await SshConnectionOptionsResolver.ResolveAsync(
            effective,
            userSnapshot,
            openSshSnapshot,
            _compositionRoot.SecretResolver,
            _compositionRoot.Options.KnownHostsPath,
            ct).ConfigureAwait(true);

        ISshTransport transport = _compositionRoot.SshTransportFactory is OmniXterm.Protocols.Ssh.SshNetTransportFactory sshFactory
            ? sshFactory.Create(PromptProxyCommandConsentOnUiThreadAsync, PromptAgentSignConfirmOnUiThreadAsync)
            : _compositionRoot.SshTransportFactory.Create(PromptProxyCommandConsentOnUiThreadAsync);
        try
        {
            Func<string, string, bool, Task<string?>> interactivePrompt =
                (title, prompt, isEchoed) => PromptSshAuthOnUiThreadAsync(
                    session, effective, endpoint, title, prompt, isEchoed);

            await Task.Run(
                () => transport.ConnectAsync(resolved.Options, PromptHostKeyOnUiThreadAsync, interactivePrompt, ct),
                ct).ConfigureAwait(true);
            return transport;
        }
        catch
        {
            await DisposeTransportSafelyAsync(transport).ConfigureAwait(true);
            throw;
        }
    }

    private void ReportSshFailureOnUiThread(TerminalHostView host, string bannerText, string statusText)
    {
        if (IsClosingOrClosed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            FeedTerminalBanner(host, bannerText);
            SetStatus(statusText);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsClosingOrClosed)
            {
                FeedTerminalBanner(host, bannerText);
                SetStatus(statusText);
            }
        });
    }

    private void OnSshTransportStateChanged(
        string sessionName,
        string guardPrefix,
        string endpoint,
        bool isConnected,
        string? reason)
    {
        if (IsClosingOrClosed)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (IsClosingOrClosed)
            {
                return;
            }

            SetStatus(isConnected
                ? $"{guardPrefix}Connected SSH '{sessionName}' ({endpoint})."
                : $"{guardPrefix}SSH '{sessionName}' ({endpoint}) disconnected: {reason ?? "Connection lost"}");
        });
    }

    private static void FeedTerminalBanner(TerminalHostView host, string ansiText) =>
        host.FeedOutput(Encoding.UTF8.GetBytes(ansiText));

    private static async Task DisposeTransportSafelyAsync(ISshTransport? transport)
    {
        if (transport is null)
        {
            return;
        }

        try
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Ignoring SSH transport dispose error: {ex.Message}");
        }
    }
}
