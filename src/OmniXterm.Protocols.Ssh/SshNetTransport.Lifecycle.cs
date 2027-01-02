using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Pool;
using OmniXterm.Protocols.Ssh.Transport;

namespace OmniXterm.Protocols.Ssh;

public sealed partial class SshNetTransport
{
    private async Task AttachLeaseLockedAsync(SshSessionLease lease)
    {
        await DetachLeaseLockedAsync().ConfigureAwait(false);
        _lease = lease;
        lease.Session.UnexpectedlyDisconnected += OnPooledSessionDisconnected;
        lease.Session.X11ChannelOpened += OnSessionX11ChannelOpened;
        lease.Session.AgentChannelOpened += OnSessionAgentChannelOpened;
        ResetGenerationCts();
    }

    private async Task DetachLeaseLockedAsync()
    {
        SshSessionLease? previous = Interlocked.Exchange(ref _lease, null);
        if (previous is null)
        {
            return;
        }

        previous.Session.UnexpectedlyDisconnected -= OnPooledSessionDisconnected;
        previous.Session.X11ChannelOpened -= OnSessionX11ChannelOpened;
        previous.Session.AgentChannelOpened -= OnSessionAgentChannelOpened;
        await previous.DisposeAsync().ConfigureAwait(false);
    }

    private async Task OpenShellChannelLockedAsync(CancellationToken ct)
    {
        await DetachShellLockedAsync().ConfigureAwait(false);
        if (_lease is null || _options is null)
        {
            throw new InvalidOperationException("SSH session is not connected.");
        }

        MultiplexedShellChannel channel = await _lease.Session.OpenShellChannelAsync(
            Volatile.Read(ref _columns),
            Volatile.Read(ref _rows),
            _options.ForwardX11,
            _options.ForwardAgent,
            ct).ConfigureAwait(false);

        channel.DataReceived += OnShellDataReceived;
        channel.Closed += OnShellClosed;
        Volatile.Write(ref _shellChannel, channel);
    }

    private async Task DetachShellLockedAsync()
    {
        MultiplexedShellChannel? previous = Interlocked.Exchange(ref _shellChannel, null);
        if (previous is null)
        {
            return;
        }

        previous.DataReceived -= OnShellDataReceived;
        previous.Closed -= OnShellClosed;
        await previous.DisposeAsync().ConfigureAwait(false);
    }

    private void OnShellDataReceived(ReadOnlyMemory<byte> chunk)
    {
        if (Volatile.Read(ref _disposed) == 0 && !chunk.IsEmpty)
        {
            DataReceived?.Invoke(chunk);
        }
    }

    private void OnShellClosed(int exitCode)
    {
        Volatile.Write(ref _exitCode, exitCode);
        Volatile.Write(ref _hasExitCode, 1);

        if (Volatile.Read(ref _intentionalClose) != 0 || Volatile.Read(ref _disposed) != 0)
        {
            RaiseExitedOnce(exitCode);
            return;
        }

        if (_lease is { IsConnected: true })
        {
            RaiseExitedOnce(exitCode);
        }
    }

    private Task OnSessionX11ChannelOpened(SshChannelOpenContext context, Stream stream, CancellationToken ct) =>
        X11ChannelOpened is { } handler ? handler(context, stream, ct) : Task.CompletedTask;

    private Task OnSessionAgentChannelOpened(SshChannelOpenContext context, Stream stream, CancellationToken ct)
    {
        if (AgentChannelOpened is { } handler)
        {
            return handler(context, stream, ct);
        }

        if (_options is { ForwardAgent: true } opts && _pool.ResolveSshAgent() is { } agent)
        {
            return SshAgentForwardingBridge.ServeChannelAsync(
                agent,
                stream,
                opts.Host,
                _agentConfirmationCallback,
                ct);
        }

        return Task.CompletedTask;
    }

    private SshSessionLease RequireActiveLease()
    {
        SshSessionLease? lease = Volatile.Read(ref _lease);
        if (lease is null || !lease.IsConnected)
        {
            throw new IOException("SSH transport is not connected.");
        }

        return lease;
    }

    private void EmitStatusBanner(string text)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        DataReceived?.Invoke(Encoding.UTF8.GetBytes(text));
    }

    private void RaiseExitedOnce(int exitCode)
    {
        if (Interlocked.Exchange(ref _exitedRaised, 1) == 0)
        {
            Exited?.Invoke(exitCode);
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
