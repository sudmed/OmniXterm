namespace OmniXterm.Contracts;

public interface ISessionTransport : IAsyncDisposable
{
    Guid SessionId { get; }

    SessionStatus Status { get; }

    event EventHandler<ReadOnlyMemory<byte>>? OutputReceived;

    Task ConnectAsync(CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default);

    Task ResizeAsync(TerminalSize size, CancellationToken cancellationToken = default);
}
