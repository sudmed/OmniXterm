using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Scrollback;

public sealed class ScrollbackStore : IDisposable
{
    private readonly Lock _syncRoot = new();
    private readonly int _maxTotalLines;
    private readonly int _hotCapacity;
    private readonly int _spillBlockLines;
    private readonly bool _enableDiskSpill;
    private readonly ScrollbackLine[] _hotRing;
    private readonly DiskSpillFile? _diskSpill;

    private int _hotHead;
    private int _hotCount;
    private long _totalEvictedLines;
    private bool _disposed;

    public ScrollbackStore(
        ScrollbackOptions? options = null,
        string? spillDirectory = null,
        IUserOnlyPathAclProtector? aclProtector = null)
    {
        ScrollbackOptions effective = options ?? new ScrollbackOptions();
        _maxTotalLines = Math.Clamp(effective.MaxTotalLines, 0, ScrollbackOptions.MaxSupportedLines);

        if (_maxTotalLines == 0)
        {
            _hotCapacity = 0;
            _spillBlockLines = 0;
            _enableDiskSpill = false;
            _hotRing = [];
            return;
        }

        int requestedHot = Math.Max(1, effective.HotRingCapacityLines);
        _hotCapacity = Math.Min(requestedHot, _maxTotalLines);
        _enableDiskSpill = effective.EnableDiskSpill && _maxTotalLines > _hotCapacity;
        _spillBlockLines = _enableDiskSpill
            ? Math.Clamp(effective.SpillBlockLines, 1, _hotCapacity)
            : 0;

        _hotRing = new ScrollbackLine[_hotCapacity];
        if (_enableDiskSpill)
        {
            _diskSpill = new DiskSpillFile(spillDirectory, aclProtector: aclProtector);
        }
    }

    public long Count
    {
        get { lock (_syncRoot) { return GetCountUnlocked(); } }
    }

    public long TotalEvictedLines
    {
        get { lock (_syncRoot) { return _totalEvictedLines; } }
    }

    public int MaxTotalLines => _maxTotalLines;

    public int HotLineCount
    {
        get { lock (_syncRoot) { return _hotCount; } }
    }

    public int SpilledBlockCount
    {
        get { lock (_syncRoot) { return _diskSpill?.BlockCount ?? 0; } }
    }

    public long DiskBytesWritten
    {
        get { lock (_syncRoot) { return _diskSpill?.BytesWritten ?? 0L; } }
    }

    public string? SpillFilePath
    {
        get { lock (_syncRoot) { return _diskSpill?.FilePath; } }
    }

    public bool IsEncryptionKeyWiped
    {
        get { lock (_syncRoot) { return _diskSpill?.IsKeyWiped ?? true; } }
    }

    public void Push(ReadOnlySpan<TerminalCell> cells, bool isWrapped)
    {
        ScrollbackLine line = _maxTotalLines == 0
            ? ScrollbackLine.Empty
            : ScrollbackLine.FromSpan(cells, isWrapped);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_maxTotalLines == 0)
            {
                return;
            }

            if (_hotCount == _hotCapacity)
            {
                if (_enableDiskSpill && _diskSpill is not null)
                {
                    SpillOldestHotBlockUnlocked();
                }
                else
                {
                    OverwriteOldestHotSlotUnlocked(line);
                    return;
                }
            }

            int writeIndex = (_hotHead + _hotCount) % _hotCapacity;
            _hotRing[writeIndex] = line;
            _hotCount++;

            EnforceMaxTotalLinesUnlocked();
        }
    }

    public ReadOnlySpan<TerminalCell> GetLineSpan(long index)
    {
        lock (_syncRoot)
        {
            return GetLineUnlocked(index).Cells;
        }
    }

    public bool IsLineWrapped(long index)
    {
        lock (_syncRoot)
        {
            return GetLineUnlocked(index).IsWrapped;
        }
    }

    public int CopyLine(long index, Span<TerminalCell> destination)
    {
        lock (_syncRoot)
        {
            ReadOnlySpan<TerminalCell> source = GetLineUnlocked(index).Cells;
            int count = Math.Min(source.Length, destination.Length);
            source[..count].CopyTo(destination);
            return count;
        }
    }

    internal bool TryPopLast(out ScrollbackLine line)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hotCount == 0 && _diskSpill is not null && _diskSpill.BlockCount > 0)
            {
                ReloadLastSpilledBlockUnlocked();
            }

            if (_hotCount == 0)
            {
                line = ScrollbackLine.Empty;
                return false;
            }

            int lastIndex = (_hotHead + _hotCount - 1) % _hotCapacity;
            line = _hotRing[lastIndex];
            _hotRing[lastIndex] = default;
            _hotCount--;
            return true;
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Array.Clear(_hotRing);
            _hotHead = 0;
            _hotCount = 0;
            _totalEvictedLines = 0;
            _diskSpill?.Clear();
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Array.Clear(_hotRing);
            _hotHead = 0;
            _hotCount = 0;
            _diskSpill?.Dispose();
        }
    }

    private long GetCountUnlocked() => (_diskSpill?.TotalLines ?? 0L) + _hotCount;

    private ScrollbackLine GetLineUnlocked(long index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long total = GetCountUnlocked();
        if (index < 0 || index >= total)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        long diskLines = _diskSpill?.TotalLines ?? 0L;
        if (index < diskLines)
        {
            return _diskSpill!.GetLine(index);
        }

        int hotOffset = (int)(index - diskLines);
        int ringIndex = (_hotHead + hotOffset) % _hotCapacity;
        return _hotRing[ringIndex];
    }

    private void SpillOldestHotBlockUnlocked()
    {
        int toSpill = Math.Min(_spillBlockLines, _hotCount);
        var batch = new ScrollbackLine[toSpill];
        for (int i = 0; i < toSpill; i++)
        {
            int idx = (_hotHead + i) % _hotCapacity;
            batch[i] = _hotRing[idx];
        }

        _diskSpill!.AppendBlock(batch);

        for (int i = 0; i < toSpill; i++)
        {
            int idx = (_hotHead + i) % _hotCapacity;
            _hotRing[idx] = default;
        }

        _hotHead = (_hotHead + toSpill) % _hotCapacity;
        _hotCount -= toSpill;
    }

    private void OverwriteOldestHotSlotUnlocked(ScrollbackLine line)
    {
        _hotRing[_hotHead] = line;
        _hotHead = (_hotHead + 1) % _hotCapacity;
        _totalEvictedLines++;
    }

    private void EnforceMaxTotalLinesUnlocked()
    {
        long overflow = GetCountUnlocked() - _maxTotalLines;
        if (overflow <= 0 || _diskSpill is null)
        {
            return;
        }

        _diskSpill.TrimOldestLines(overflow);
        _totalEvictedLines += overflow;
    }

    private void ReloadLastSpilledBlockUnlocked()
    {
        ScrollbackLine[]? restored = _diskSpill?.PopLastBlock();
        if (restored is null || restored.Length == 0)
        {
            return;
        }

        _hotHead = 0;
        _hotCount = Math.Min(restored.Length, _hotCapacity);
        int start = restored.Length - _hotCount;
        for (int i = 0; i < _hotCount; i++)
        {
            _hotRing[i] = restored[start + i];
        }
    }
}
