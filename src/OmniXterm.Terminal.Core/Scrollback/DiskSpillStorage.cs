using System.Buffers;
using System.Security.Cryptography;

namespace OmniXterm.Terminal.Core.Scrollback;

internal readonly record struct SpillBlockDescriptor(
    long BlockId,
    long FileOffset,
    int CompressedLength,
    int RawLineCount,
    int TrimmedStart,
    long GlobalStartLine)
{
    public int ActiveLineCount => RawLineCount - TrimmedStart;

    public long ActiveGlobalStart => GlobalStartLine + TrimmedStart;
}

internal sealed class DiskSpillStorage : IDisposable
{
    private readonly string _directory;
    private FileStream? _stream;
    private string? _filePath;

    public DiskSpillStorage(string? spillDirectory)
    {
        _directory = ResolveAndValidateDirectory(spillDirectory);
    }

    public string? FilePath => _filePath;

    public bool IsOpen => _stream is not null;

    public (long Offset, int CompressedLength) WriteBlock(ReadOnlySpan<ScrollbackLine> lines)
    {
        EnsureStreamOpen();
        byte[] compressed = ScrollbackBlockSerializer.CompressBlock(lines);
        try
        {
            long offset = _stream!.Length;
            _stream.Seek(offset, SeekOrigin.Begin);
            _stream.Write(compressed, 0, compressed.Length);
            return (offset, compressed.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compressed);
        }
    }

    public ScrollbackLine[] ReadBlock(SpillBlockDescriptor descriptor)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Spill file stream is not open.");
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(descriptor.CompressedLength);
        try
        {
            ReadExact(_stream, descriptor.FileOffset, rented, descriptor.CompressedLength);
            return ScrollbackBlockSerializer.DecompressBlock(rented, descriptor.CompressedLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, descriptor.CompressedLength));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public void CompactInPlace(List<SpillBlockDescriptor> blocks)
    {
        if (_stream is null)
        {
            return;
        }

        long writeOffset = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            SpillBlockDescriptor block = blocks[i];
            if (block.FileOffset != writeOffset)
            {
                RelocateBlock(block.FileOffset, writeOffset, block.CompressedLength);
                blocks[i] = block with { FileOffset = writeOffset };
            }

            writeOffset += block.CompressedLength;
        }

        Truncate(writeOffset);
    }

    public void Truncate(long length)
    {
        if (_stream is not null)
        {
            _stream.SetLength(length);
            _stream.Seek(length, SeekOrigin.Begin);
        }
    }

    public string? DetachAndClose()
    {
        string? path = _filePath;
        _stream?.Dispose();
        _stream = null;
        _filePath = null;
        return path;
    }

    public void Dispose()
    {
        _ = TryDeleteFile(DetachAndClose());
    }

    internal static string ResolveAndValidateDirectory(string? spillDirectory)
    {
        if (string.IsNullOrWhiteSpace(spillDirectory))
        {
            return Path.GetTempPath();
        }

        if (!Path.IsPathFullyQualified(spillDirectory))
        {
            throw new ArgumentException("Spill directory must be a fully qualified path.", nameof(spillDirectory));
        }

        string[] segments = spillDirectory.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] is ".." or ".")
            {
                throw new ArgumentException("Spill directory must not contain relative traversal segments.", nameof(spillDirectory));
            }
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(spillDirectory);
        }
        catch (Exception ex) when (ex is NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException("Spill directory path is invalid.", nameof(spillDirectory), ex);
        }

        string normalizedInput = Path.TrimEndingDirectorySeparator(
            spillDirectory.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
        string normalizedFull = Path.TrimEndingDirectorySeparator(fullPath);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!string.Equals(normalizedInput, normalizedFull, comparison))
        {
            throw new ArgumentException("Spill directory path is not canonical.", nameof(spillDirectory));
        }

        return fullPath;
    }

    internal static bool TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return true;
        }

        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void EnsureStreamOpen()
    {
        if (_stream is not null)
        {
            return;
        }

        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, $"omnixterm-scrollback-{Guid.NewGuid():N}.tmp");
        _stream = new FileStream(
            _filePath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 16_384,
            FileOptions.RandomAccess | FileOptions.DeleteOnClose);
    }

    private void RelocateBlock(long sourceOffset, long destinationOffset, int length)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            ReadExact(_stream!, sourceOffset, rented, length);
            _stream!.Seek(destinationOffset, SeekOrigin.Begin);
            _stream.Write(rented, 0, length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, length));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void ReadExact(FileStream stream, long offset, byte[] buffer, int length)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        int totalRead = 0;
        while (totalRead < length)
        {
            int read = stream.Read(buffer, totalRead, length - totalRead);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected end of scrollback spill file.");
            }

            totalRead += read;
        }
    }
}
