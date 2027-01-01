using OmniXterm.Contracts.Security;

namespace OmniXterm.Terminal.Core.Scrollback;

internal sealed class DiskSpillFile : IDisposable
{
    private const int DefaultLruCacheCapacity = 16;
    private const long MinCompactionDeadBytes = 4_096;
    private const int MinCompactionDeadBlocks = 8;

    private readonly Lock _syncRoot = new();
    private readonly List<SpillBlockDescriptor> _blocks = [];
    private readonly DiskSpillLruCache _cache;
    private readonly DiskSpillStorage _storage;

    private long _nextBlockId;
    private long _nextGlobalLine;
    private long _evictedBaseLine;
    private long _totalLines;
    private long _bytesWritten;
    private long _liveBytes;
    private long _deadBytes;
    private int _evictedBlockCount;
    private bool _disposed;

    public DiskSpillFile(
        string? spillDirectory = null,
        int lruCacheCapacity = DefaultLruCacheCapacity,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        _storage = new DiskSpillStorage(spillDirectory, aclProtector);
        _cache = new DiskSpillLruCache(lruCacheCapacity);
    }

    public long TotalLines
    {
        get { lock (_syncRoot) { return _totalLines; } }
    }

    public int BlockCount
    {
        get { lock (_syncRoot) { return _blocks.Count; } }
    }

    public long BytesWritten
    {
        get { lock (_syncRoot) { return _bytesWritten; } }
    }

    public string? FilePath
    {
        get { lock (_syncRoot) { return _storage.FilePath; } }
    }

    public bool IsKeyWiped
    {
        get { lock (_syncRoot) { return _storage.IsKeyWiped; } }
    }

    public void AppendBlock(ReadOnlySpan<ScrollbackLine> lines)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (lines.IsEmpty)
            {
                return;
            }

            long blockId = _nextBlockId;
            (long offset, int encryptedLength) = _storage.WriteBlock(blockId, lines);
            _nextBlockId = blockId + 1;
            _blocks.Add(new SpillBlockDescriptor(
                blockId,
                offset,
                encryptedLength,
                lines.Length,
                0,
                _nextGlobalLine));
            _nextGlobalLine += lines.Length;
            _totalLines += lines.Length;
            _bytesWritten += encryptedLength;
            _liveBytes += encryptedLength;
        }
    }

    public ScrollbackLine GetLine(long index)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (index < 0 || index >= _totalLines)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            (int blockIndex, int localOffset) = LocateBlock(index);
            SpillBlockDescriptor descriptor = _blocks[blockIndex];
            ScrollbackLine[] blockLines = ReadBlockCached(descriptor);
            return blockLines[descriptor.TrimmedStart + localOffset];
        }
    }

    public ScrollbackLine[]? PopLastBlock()
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_blocks.Count == 0)
            {
                return null;
            }

            int lastIdx = _blocks.Count - 1;
            SpillBlockDescriptor descriptor = _blocks[lastIdx];
            ScrollbackLine[] allLines = ReadBlockCached(descriptor);
            _blocks.RemoveAt(lastIdx);
            _cache.Remove(descriptor.BlockId);
            _totalLines -= descriptor.ActiveLineCount;
            _nextGlobalLine -= descriptor.RawLineCount;
            _liveBytes -= descriptor.EncryptedLength;

            if (_blocks.Count == 0)
            {
                _evictedBaseLine = _nextGlobalLine;
                ResetStreamLength();
            }
            else
            {
                _storage.Truncate(descriptor.FileOffset);
                CompactIfNeeded();
            }

            return SliceActiveLines(allLines, descriptor);
        }
    }

    public void TrimOldestLines(long countToDrop)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long remaining = Math.Min(countToDrop, _totalLines);
            while (remaining > 0 && _blocks.Count > 0)
            {
                remaining = TrimHeadBlock(remaining);
            }

            if (_blocks.Count == 0)
            {
                _nextGlobalLine = 0;
                _evictedBaseLine = 0;
                ResetStreamLength();
            }
            else
            {
                CompactIfNeeded();
            }
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _blocks.Clear();
            _cache.Clear();
            _totalLines = 0;
            _nextGlobalLine = 0;
            _evictedBaseLine = 0;
            _bytesWritten = 0;
            ResetStreamLength();
        }
    }

    public void Dispose()
    {
        string? path;
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _blocks.Clear();
            _cache.Clear();
            _totalLines = 0;
            _liveBytes = 0;
            _deadBytes = 0;
            _evictedBlockCount = 0;
            path = _storage.DetachAndClose();
        }

        _ = DiskSpillStorage.TryDeleteFile(path);
    }

    private long TrimHeadBlock(long remaining)
    {
        SpillBlockDescriptor head = _blocks[0];
        if (remaining >= head.ActiveLineCount)
        {
            _totalLines -= head.ActiveLineCount;
            _evictedBaseLine += head.ActiveLineCount;
            _liveBytes -= head.EncryptedLength;
            _deadBytes += head.EncryptedLength;
            _evictedBlockCount++;
            _cache.Remove(head.BlockId);
            _blocks.RemoveAt(0);
            return remaining - head.ActiveLineCount;
        }

        int drop = (int)remaining;
        _blocks[0] = head with { TrimmedStart = head.TrimmedStart + drop };
        _totalLines -= drop;
        _evictedBaseLine += drop;
        return 0;
    }

    private (int BlockIndex, int LocalOffset) LocateBlock(long index)
    {
        if (_blocks.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        long targetGlobal = _evictedBaseLine + index;
        int low = 0;
        int high = _blocks.Count - 1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            SpillBlockDescriptor block = _blocks[mid];
            long start = block.ActiveGlobalStart;
            long end = start + block.ActiveLineCount;

            if (targetGlobal < start)
            {
                high = mid - 1;
            }
            else if (targetGlobal >= end)
            {
                low = mid + 1;
            }
            else
            {
                return (mid, (int)(targetGlobal - start));
            }
        }

        throw new ArgumentOutOfRangeException(nameof(index));
    }

    private ScrollbackLine[] ReadBlockCached(SpillBlockDescriptor descriptor)
    {
        if (_cache.TryGet(descriptor.BlockId, out ScrollbackLine[] cached))
        {
            return cached;
        }

        ScrollbackLine[] lines = _storage.ReadBlock(descriptor);
        _cache.Put(descriptor.BlockId, lines);
        return lines;
    }

    private void CompactIfNeeded()
    {
        if (!_storage.IsOpen || _deadBytes <= 0)
        {
            return;
        }

        bool exceedsBytes = _deadBytes >= Math.Max(_liveBytes, MinCompactionDeadBytes);
        bool exceedsBlocks = _evictedBlockCount >= Math.Max(_blocks.Count, MinCompactionDeadBlocks);
        if (exceedsBytes || exceedsBlocks)
        {
            _storage.CompactInPlace(_blocks);
            _deadBytes = 0;
            _evictedBlockCount = 0;
        }
    }

    private void ResetStreamLength()
    {
        _liveBytes = 0;
        _deadBytes = 0;
        _evictedBlockCount = 0;
        _storage.Truncate(0);
    }

    private static ScrollbackLine[] SliceActiveLines(ScrollbackLine[] allLines, SpillBlockDescriptor descriptor)
    {
        if (descriptor.TrimmedStart == 0)
        {
            return allLines;
        }

        int activeCount = descriptor.ActiveLineCount;
        var sliced = new ScrollbackLine[activeCount];
        Array.Copy(allLines, descriptor.TrimmedStart, sliced, 0, activeCount);
        return sliced;
    }
}
