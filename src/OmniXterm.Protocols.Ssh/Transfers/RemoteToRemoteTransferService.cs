using System.Buffers;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Scp;
using OmniXterm.Protocols.Ssh.Sftp;

namespace OmniXterm.Protocols.Ssh.Transfers;

public sealed class RemoteToRemoteTransferService : IRemoteToRemoteTransferService
{
    public const int MinChunkBytes = 16_384;
    public const int DefaultChunkBytes = 65_536;
    public const int MaxChunkBytes = 262_144;
    private const int DefaultPipelineDepth = 4;

    private readonly int _chunkBytes;
    private readonly int _pipelineDepth;

    public RemoteToRemoteTransferService(
        int chunkBytes = DefaultChunkBytes,
        int pipelineDepth = DefaultPipelineDepth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkBytes, MinChunkBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chunkBytes, MaxChunkBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(pipelineDepth, 1);

        _chunkBytes = chunkBytes;
        _pipelineDepth = pipelineDepth;
    }

    public int ChunkBytes => _chunkBytes;

    public int PipelineDepth => _pipelineDepth;

    public async Task RelayFileAsync(
        ISftpClient sourceClient,
        string sourcePath,
        ISftpClient destinationClient,
        string destinationPath,
        long resumeOffset = 0,
        IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceClient);
        ArgumentNullException.ThrowIfNull(destinationClient);
        ArgumentOutOfRangeException.ThrowIfNegative(resumeOffset);

        string normalizedSource = RemotePathHelper.NormalizeRemotePath(sourcePath);
        string normalizedDestination = RemotePathHelper.NormalizeRemotePath(destinationPath);

        await using Stream sourceStream = await sourceClient
            .OpenReadAsync(normalizedSource, resumeOffset, ct)
            .ConfigureAwait(false);
        await using Stream destinationStream = await destinationClient
            .OpenWriteAsync(normalizedDestination, resumeOffset, truncate: resumeOffset == 0, ct)
            .ConfigureAwait(false);

        await RelayStreamsAsync(sourceStream, destinationStream, resumeOffset, progress, ct)
            .ConfigureAwait(false);
    }

    public async Task DirectTransferAsync(
        ISshTransport sourceTransport,
        string sourceHost,
        string sourcePath,
        RemoteHostEndpoint destinationEndpoint,
        string destinationPath,
        Func<DirectTransferSecurityWarning, Task<bool>>? confirmDirectTransferAsync,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceTransport);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceHost);
        ArgumentNullException.ThrowIfNull(destinationEndpoint);

        string normalizedSource = RemotePathHelper.NormalizeRemotePath(sourcePath);
        string normalizedDestination = RemotePathHelper.NormalizeRemotePath(destinationPath);

        await EnsureDirectTransferConfirmedAsync(
            sourceHost,
            destinationEndpoint.Host,
            normalizedSource,
            normalizedDestination,
            confirmDirectTransferAsync).ConfigureAwait(false);

        string command = ScpPathSanitizer.BuildDirectHostToHostScpCommand(
            normalizedSource,
            destinationEndpoint,
            normalizedDestination);

        TimeSpan effectiveTimeout = timeout is { Ticks: > 0 } ? timeout.Value : TimeSpan.FromMinutes(30);
        SshExecResult result = await sourceTransport
            .ExecuteCommandAsync(command, effectiveTimeout, maxOutputBytes: 16_384, ct)
            .ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            string details = string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardOutput.Trim()
                : result.StandardError.Trim();
            throw new IOException(
                $"Direct host-to-host SCP transfer failed (exit code {result.ExitCode}): {details}");
        }
    }

    internal async Task RelayStreamsAsync(
        Stream sourceStream,
        Stream destinationStream,
        long initialOffset,
        IProgress<long>? progress,
        CancellationToken ct)
    {
        Channel<RentedChunk> channel = Channel.CreateBounded<RentedChunk>(
            new BoundedChannelOptions(_pipelineDepth)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task readerTask = ProduceChunksAsync(sourceStream, channel.Writer, linkedCts);
        Task writerTask = ConsumeChunksAsync(destinationStream, channel.Reader, initialOffset, progress, linkedCts);

        try
        {
            await AwaitRelayTasksAsync(readerTask, writerTask).ConfigureAwait(false);
        }
        finally
        {
            DrainAndReturnBuffers(channel.Reader);
        }
    }

    private static async Task EnsureDirectTransferConfirmedAsync(
        string sourceHost,
        string destinationHost,
        string normalizedSource,
        string normalizedDestination,
        Func<DirectTransferSecurityWarning, Task<bool>>? confirmDirectTransferAsync)
    {
        if (confirmDirectTransferAsync is null)
        {
            throw new UnauthorizedAccessException(
                "Direct host-to-host transfer is disabled by default and requires explicit confirmation.");
        }

        var warning = new DirectTransferSecurityWarning(
            SourceHost: sourceHost,
            DestinationHost: destinationHost,
            SourcePath: normalizedSource,
            DestinationPath: normalizedDestination,
            WarningMessage:
                $"Direct host-to-host transfer runs SCP on '{sourceHost}' toward '{destinationHost}', " +
                "requiring direct network reachability and exposing host credentials or SSH agent between remote hosts. " +
                "Use Client-Relay mode unless you explicitly trust both hosts.");

        bool confirmed = await confirmDirectTransferAsync(warning).ConfigureAwait(false);
        if (!confirmed)
        {
            throw new UnauthorizedAccessException("Direct host-to-host transfer was declined by the user.");
        }
    }

    private static async Task AwaitRelayTasksAsync(Task readerTask, Task writerTask)
    {
        try
        {
            await Task.WhenAll(readerTask, writerTask).ConfigureAwait(false);
        }
        catch
        {
            Exception? nonCancelFailure = FindNonCancellationFailure(readerTask, writerTask);
            if (nonCancelFailure is not null)
            {
                ExceptionDispatchInfo.Capture(nonCancelFailure).Throw();
            }

            throw;
        }
    }

    private static Exception? FindNonCancellationFailure(params Task[] tasks)
    {
        foreach (Task task in tasks)
        {
            if (task.Exception is not { } aggregate)
            {
                continue;
            }

            foreach (Exception inner in aggregate.Flatten().InnerExceptions)
            {
                if (inner is not OperationCanceledException)
                {
                    return inner;
                }
            }
        }

        return null;
    }

    private async Task ProduceChunksAsync(
        Stream sourceStream,
        ChannelWriter<RentedChunk> writer,
        CancellationTokenSource linkedCts)
    {
        Exception? failure = null;
        try
        {
            while (await ReadAndEnqueueChunkAsync(sourceStream, writer, linkedCts.Token).ConfigureAwait(false))
            {
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            await linkedCts.CancelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            writer.TryComplete(failure);
        }
    }

    private async Task<bool> ReadAndEnqueueChunkAsync(
        Stream sourceStream,
        ChannelWriter<RentedChunk> writer,
        CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(_chunkBytes);
        bool handedOff = false;
        try
        {
            int read = await sourceStream.ReadAsync(buffer.AsMemory(0, _chunkBytes), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            await writer.WriteAsync(new RentedChunk(buffer, read), ct).ConfigureAwait(false);
            handedOff = true;
            return true;
        }
        finally
        {
            if (!handedOff)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private static async Task ConsumeChunksAsync(
        Stream destinationStream,
        ChannelReader<RentedChunk> reader,
        long initialOffset,
        IProgress<long>? progress,
        CancellationTokenSource linkedCts)
    {
        long transferred = initialOffset;
        if (transferred > 0)
        {
            progress?.Report(transferred);
        }

        try
        {
            await foreach (RentedChunk chunk in reader.ReadAllAsync(linkedCts.Token).ConfigureAwait(false))
            {
                try
                {
                    await destinationStream
                        .WriteAsync(chunk.Buffer.AsMemory(0, chunk.Length), linkedCts.Token)
                        .ConfigureAwait(false);
                    transferred += chunk.Length;
                    progress?.Report(transferred);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(chunk.Buffer);
                }
            }

            await destinationStream.FlushAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch
        {
            await linkedCts.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void DrainAndReturnBuffers(ChannelReader<RentedChunk> reader)
    {
        while (reader.TryRead(out RentedChunk leftover))
        {
            ArrayPool<byte>.Shared.Return(leftover.Buffer);
        }
    }

    private readonly record struct RentedChunk(byte[] Buffer, int Length);
}
