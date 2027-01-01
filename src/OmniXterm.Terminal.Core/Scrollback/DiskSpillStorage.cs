using System.Buffers;
using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Terminal.Core.Scrollback;

internal readonly record struct SpillBlockDescriptor(
    long BlockId,
    long FileOffset,
    int EncryptedLength,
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
    private readonly IUserOnlyPathAclProtector? _aclProtector;
    private readonly ScrollbackBlockCipher _cipher = new();
    private FileStream? _stream;
    private string? _filePath;

    public DiskSpillStorage(string? spillDirectory, IUserOnlyPathAclProtector? aclProtector = null)
    {
        _directory = ResolveAndValidateDirectory(spillDirectory);
        _aclProtector = aclProtector;
    }

    public string? FilePath => _filePath;

    public bool IsOpen => _stream is not null;

    public bool IsKeyWiped => _cipher.IsKeyWiped;

    public (long Offset, int EncryptedLength) WriteBlock(long blockId, ReadOnlySpan<ScrollbackLine> lines)
    {
        EnsureStreamOpen();
        byte[] compressed = ScrollbackBlockSerializer.CompressBlock(lines);
        byte[]? encrypted = null;
        try
        {
            encrypted = _cipher.EncryptBlock(blockId, lines.Length, compressed);
            long offset = _stream!.Length;
            _stream.Seek(offset, SeekOrigin.Begin);
            _stream.Write(encrypted, 0, encrypted.Length);
            _stream.Flush();
            return (offset, encrypted.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(compressed);
            if (encrypted is not null)
            {
                CryptographicOperations.ZeroMemory(encrypted);
            }
        }
    }

    public ScrollbackLine[] ReadBlock(SpillBlockDescriptor descriptor)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Spill file stream is not open.");
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(descriptor.EncryptedLength);
        byte[]? compressedPlaintext = null;
        try
        {
            ReadExact(_stream, descriptor.FileOffset, rented, descriptor.EncryptedLength);
            compressedPlaintext = _cipher.DecryptBlock(
                descriptor.BlockId,
                descriptor.RawLineCount,
                rented.AsSpan(0, descriptor.EncryptedLength));
            return ScrollbackBlockSerializer.DecompressBlock(compressedPlaintext, compressedPlaintext.Length);
        }
        finally
        {
            if (compressedPlaintext is not null)
            {
                CryptographicOperations.ZeroMemory(compressedPlaintext);
            }

            CryptographicOperations.ZeroMemory(rented.AsSpan(0, descriptor.EncryptedLength));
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
                RelocateBlock(block.FileOffset, writeOffset, block.EncryptedLength);
                blocks[i] = block with { FileOffset = writeOffset };
            }

            writeOffset += block.EncryptedLength;
        }

        Truncate(writeOffset);
        _stream.Flush();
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
        _cipher.Dispose();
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
            return ScrollbackSecurityDefaults.GetDefaultSpillDirectory();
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

        CreateSpillDirectory();
        string candidatePath = Path.Combine(
            _directory,
            $"omnixterm-scrollback-{Guid.NewGuid():N}{ScrollbackOrphanCleaner.SpillFileExtension}");

        FileStream? createdStream = null;
        try
        {
            createdStream = OpenSpillFileStream(candidatePath);
            ScrollbackSecurityDefaults.ProtectFile(candidatePath, _aclProtector);
            _filePath = candidatePath;
            _stream = createdStream;
            createdStream = null;
        }
        finally
        {
            if (createdStream is not null)
            {
                createdStream.Dispose();
                _ = TryDeleteFile(candidatePath);
            }
        }
    }

    private void CreateSpillDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_directory);
        }
        else
        {
            Directory.CreateDirectory(
                _directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        ScrollbackSecurityDefaults.ProtectDirectory(_directory, _aclProtector);
    }

    private static FileStream OpenSpillFileStream(string path)
    {
        var streamOptions = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.ReadWrite,
            BufferSize = 16_384,
            Options = FileOptions.RandomAccess | FileOptions.DeleteOnClose,
        };

        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, streamOptions);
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
