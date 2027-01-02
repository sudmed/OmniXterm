using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed partial class SftpCommanderViewModel : ObservableObject, IDisposable
{
    private readonly ITransferQueue _transferQueue;
    private readonly Func<DirectTransferSecurityWarning, Task<bool>>? _directTransferConfirmer;
    private readonly ConcurrentDictionary<string, PendingMoveCleanup> _pendingMoves = new(StringComparer.Ordinal);
    private bool _disposed;

    [ObservableProperty]
    private bool _isDirectHostToHostMode;

    [ObservableProperty]
    private string _statusMessage = "F5 Copy • F6 Move • F7 Mkdir • F8 Delete • Tab Switch Pane";

    public SftpCommanderViewModel(
        ITransferQueue transferQueue,
        IReadOnlyList<SshSessionBinding> activeSessions,
        SshSessionBinding? primaryRemoteSession = null,
        Func<DirectTransferSecurityWarning, Task<bool>>? directTransferConfirmer = null)
    {
        ArgumentNullException.ThrowIfNull(transferQueue);
        ArgumentNullException.ThrowIfNull(activeSessions);

        _transferQueue = transferQueue;
        _directTransferConfirmer = directTransferConfirmer;
        TransferStrip = new TransferQueueStripViewModel(transferQueue);
        _transferQueue.ProgressChanged += OnTransferProgressChanged;

        var sources = new List<CommanderSourceOption> { CommanderSourceOption.Local };
        foreach (SshSessionBinding session in activeSessions)
        {
            if (!session.IsDisposed)
            {
                sources.Add(new CommanderSourceOption(
                    session.SessionId,
                    $"SSH: {session.DisplayName} ({session.Endpoint.Host})",
                    IsLocal: false,
                    RemoteBinding: session));
            }
        }

        CommanderSourceOption rightDefault = sources.FirstOrDefault(
            s => !s.IsLocal && primaryRemoteSession is not null && s.Id == primaryRemoteSession.SessionId)
            ?? sources.FirstOrDefault(static s => !s.IsLocal)
            ?? CommanderSourceOption.Local;

        LeftPane = new SftpCommanderPaneViewModel("Left", sources, CommanderSourceOption.Local) { IsActive = true };
        RightPane = new SftpCommanderPaneViewModel("Right", sources, rightDefault) { IsActive = false };
    }

    public SftpCommanderPaneViewModel LeftPane { get; }

    public SftpCommanderPaneViewModel RightPane { get; }

    public TransferQueueStripViewModel TransferStrip { get; }

    public SftpCommanderPaneViewModel ActivePane => LeftPane.IsActive ? LeftPane : RightPane;

    public SftpCommanderPaneViewModel OppositePane => LeftPane.IsActive ? RightPane : LeftPane;

    public RemoteTransferMode SelectedRemoteMode => IsDirectHostToHostMode
        ? RemoteTransferMode.DirectHostToHost
        : RemoteTransferMode.ClientRelay;

    public string RemoteModeDescription => IsDirectHostToHostMode
        ? "Direct Host-to-Host SCP (opt-in; requires explicit security confirmation)"
        : "Client-Relay (in-memory stream; zero disk intermediates)";

    public async Task InitializeAsync(string? leftInitialPath = null, string? rightInitialPath = null, CancellationToken ct = default)
    {
        await LeftPane.InitializeAsync(leftInitialPath, ct).ConfigureAwait(true);
        await RightPane.InitializeAsync(rightInitialPath, ct).ConfigureAwait(true);
    }

    public void SetActivePane(SftpCommanderPaneViewModel pane)
    {
        LeftPane.IsActive = ReferenceEquals(pane, LeftPane);
        RightPane.IsActive = ReferenceEquals(pane, RightPane);
    }

    public void SwitchActivePane() => SetActivePane(LeftPane.IsActive ? RightPane : LeftPane);

    public Task<string?> CopySelectedAsync(CancellationToken ct = default) =>
        ActivePane.SelectedEntry is { } entry
            ? TransferEntryAsync(ActivePane, OppositePane, entry, isMove: false, ct)
            : Task.FromResult<string?>(null);

    public Task<string?> MoveSelectedAsync(CancellationToken ct = default) =>
        ActivePane.SelectedEntry is { } entry
            ? TransferEntryAsync(ActivePane, OppositePane, entry, isMove: true, ct)
            : Task.FromResult<string?>(null);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _transferQueue.ProgressChanged -= OnTransferProgressChanged;
        TransferStrip.Dispose();
    }

    partial void OnIsDirectHostToHostModeChanged(bool value)
    {
        OnPropertyChanged(nameof(SelectedRemoteMode));
        OnPropertyChanged(nameof(RemoteModeDescription));
    }

    private sealed record PendingMoveCleanup(SftpCommanderPaneViewModel SourcePane, SftpFileItemViewModel Entry);
}
