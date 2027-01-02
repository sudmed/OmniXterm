using System.Diagnostics;
using Avalonia.Threading;
using OmniXterm.UI.Controls.Layout;
using OmniXterm.UI.Controls.Terminal;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sftp;

namespace OmniXterm.UI.Views;

public sealed partial class MainWindow
{
    private void AttachSshHostHandlers(TerminalHostView host, SshSessionBinding binding)
    {
        _sshBindings[host] = binding;
        Action<string> osc7Handler = payload => OnSshHostWorkingDirectoryChanged(host, binding, payload);
        Action outputHandler = () => OnSshHostOutputProcessed(host, binding);
        Action<int> exitHandler = exitCode =>
        {
            _ = exitCode;
            _ = UnregisterSshHostBindingAsync(host);
        };
        Func<TerminalHostView, ValueTask> disposingAsyncHandler = h => new ValueTask(UnregisterSshHostBindingAsync(h));
        Action<TerminalHostView> disposingSyncHandler = h => { _ = UnregisterSshHostBindingAsync(h); };

        _osc7Handlers[host] = osc7Handler;
        _outputProcessedHandlers[host] = outputHandler;
        _sshExitHandlers[host] = exitHandler;
        _hostDisposingAsyncHandlers[host] = disposingAsyncHandler;
        _hostDisposingSyncHandlers[host] = disposingSyncHandler;

        host.WorkingDirectoryChanged += osc7Handler;
        host.SessionController.OutputProcessed += outputHandler;
        host.SessionExited += exitHandler;
        host.DisposingAsync += disposingAsyncHandler;
        host.DisposingSync += disposingSyncHandler;
    }

    private void DetachSshHostHandlers(TerminalHostView host)
    {
        if (_osc7Handlers.Remove(host, out Action<string>? osc7Handler))
        {
            host.WorkingDirectoryChanged -= osc7Handler;
        }

        if (_outputProcessedHandlers.Remove(host, out Action? outputHandler))
        {
            host.SessionController.OutputProcessed -= outputHandler;
        }

        if (_sshExitHandlers.Remove(host, out Action<int>? exitHandler))
        {
            host.SessionExited -= exitHandler;
        }

        if (_hostDisposingAsyncHandlers.Remove(host, out Func<TerminalHostView, ValueTask>? asyncHandler))
        {
            host.DisposingAsync -= asyncHandler;
        }

        if (_hostDisposingSyncHandlers.Remove(host, out Action<TerminalHostView>? syncHandler))
        {
            host.DisposingSync -= syncHandler;
        }
    }

    private void TransferSshBindingsForTab(WorkspaceTab tab, MainWindow targetWindow)
    {
        foreach (TerminalHostView host in tab.Hosts.Values)
        {
            if (!_sshBindings.Remove(host, out SshSessionBinding? binding))
            {
                continue;
            }

            DetachSshHostHandlers(host);
            if (!targetWindow.IsClosingOrClosed && !binding.IsDisposed)
            {
                targetWindow.AttachSshHostHandlers(host, binding);
            }
        }

        _ = SyncSftpToActiveTerminalHostAsync();
        _ = targetWindow.SyncSftpToActiveTerminalHostAsync();
        TransferSessionHealthFocus(tab, targetWindow);
    }

    private void OnSshHostWorkingDirectoryChanged(
        TerminalHostView host,
        SshSessionBinding binding,
        string rawOsc7Payload)
    {
        binding.LastOsc7Payload = rawOsc7Payload;
        if (IsClosingOrClosed)
        {
            return;
        }

        void Forward()
        {
            if (IsClosingOrClosed
                || DataContext is not MainWindowViewModel { SftpBrowser: { } sftpVm }
                || !ReferenceEquals(WorkspaceHost.ActiveTerminalHost, host)
                || !ReferenceEquals(sftpVm.ActiveBinding, binding))
            {
                return;
            }

            _ = sftpVm.HandleTerminalWorkingDirectoryChangedAsync(rawOsc7Payload);
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Forward();
        }
        else
        {
            Dispatcher.UIThread.Post(Forward);
        }
    }

    private void OnSshHostOutputProcessed(TerminalHostView host, SshSessionBinding binding)
    {
        if (IsClosingOrClosed || binding.IsDisposed || binding.HasReceivedValidOsc7)
        {
            return;
        }

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSshHostOutputProcessed(host, binding));
            return;
        }

        if (DataContext is not MainWindowViewModel { SftpBrowser: { FollowTerminalFolder: true } sftpVm }
            || !ReferenceEquals(WorkspaceHost.ActiveTerminalHost, host)
            || !ReferenceEquals(sftpVm.ActiveBinding, binding))
        {
            return;
        }

        string? line = host.SessionController.TryReadLastNonEmptyViewportLine();
        if (!string.IsNullOrWhiteSpace(line))
        {
            _ = sftpVm.HandlePassivePromptLineAsync(line);
        }
    }

    private async Task UnregisterSshHostBindingAsync(TerminalHostView host)
    {
        DetachSshHostHandlers(host);

        if (!_sshBindings.Remove(host, out SshSessionBinding? binding))
        {
            return;
        }

        await ClearSftpSelectionIfBoundAsync(binding).ConfigureAwait(false);
        await UnregisterSessionHealthAsync(binding).ConfigureAwait(false);

        if (_compositionRoot is not null)
        {
            await _compositionRoot.RemoteFileEditSyncService.CleanupSessionAsync(binding.SessionId).ConfigureAwait(false);
        }

        await binding.DisposeAsync().ConfigureAwait(false);
    }

    private async Task ClearSftpSelectionIfBoundAsync(SshSessionBinding binding)
    {
        async Task UnbindOnUiAsync()
        {
            if (DataContext is MainWindowViewModel { SftpBrowser: { } sftpVm }
                && ReferenceEquals(sftpVm.ActiveBinding, binding))
            {
                await sftpVm.BindSessionAsync(null).ConfigureAwait(true);
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            await UnbindOnUiAsync().ConfigureAwait(true);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(UnbindOnUiAsync).ConfigureAwait(false);
        }
    }

    private async Task DisposeAllSftpBindingsAsync()
    {
        TerminalHostView[] hosts = _sshBindings.Keys.ToArray();
        foreach (TerminalHostView host in hosts)
        {
            try
            {
                await UnregisterSshHostBindingAsync(host).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ignoring SFTP binding dispose error during close: {ex.Message}");
            }
        }
    }
}
