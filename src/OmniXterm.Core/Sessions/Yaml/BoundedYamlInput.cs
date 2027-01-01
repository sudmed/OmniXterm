using System.Text;

namespace OmniXterm.Core.Sessions.Yaml;

internal sealed class BoundedReadStream : Stream
{
    private readonly Stream _inner;
    private readonly long _maxBytes;
    private long _bytesRead;

    public BoundedReadStream(Stream inner, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        if (inner.CanSeek && inner.Length > maxBytes)
        {
            throw CreateLimitExceededException(maxBytes);
        }

        _inner = inner;
        _maxBytes = maxBytes;
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _bytesRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ThrowIfLimitExceeded();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        long remaining = _maxBytes - _bytesRead;
        int toRead = remaining < buffer.Length ? (int)remaining + 1 : buffer.Length;
        int read = _inner.Read(buffer[..toRead]);
        AccountBytes(read);
        return read;
    }

    public override int ReadByte()
    {
        ThrowIfLimitExceeded();
        int value = _inner.ReadByte();
        if (value >= 0)
        {
            AccountBytes(1);
        }

        return value;
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void AccountBytes(int count)
    {
        _bytesRead += count;
        ThrowIfLimitExceeded();
    }

    private void ThrowIfLimitExceeded()
    {
        if (_bytesRead > _maxBytes)
        {
            throw CreateLimitExceededException(_maxBytes);
        }
    }

    internal static InvalidDataException CreateLimitExceededException(long maxBytes) =>
        new($"YAML input exceeds maximum allowed size of {maxBytes} bytes.");
}

internal sealed class BoundedTextReader : TextReader
{
    private readonly TextReader _inner;
    private readonly long _maxBytes;
    private long _bytesRead;
    private bool _hasPendingHighSurrogate;

    public BoundedTextReader(TextReader inner, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _inner = inner;
        _maxBytes = maxBytes;
    }

    public override int Peek() => _inner.Peek();

    public override int Read()
    {
        ThrowIfLimitExceeded();
        int ch = _inner.Read();
        if (ch < 0)
        {
            FlushPendingSurrogate();
            return ch;
        }

        char single = (char)ch;
        AccountChars(new ReadOnlySpan<char>(in single));
        return ch;
    }

    public override int Read(char[] buffer, int index, int count) =>
        Read(buffer.AsSpan(index, count));

    public override int Read(Span<char> buffer)
    {
        ThrowIfLimitExceeded();
        if (buffer.IsEmpty)
        {
            return 0;
        }

        long remaining = _maxBytes - _bytesRead;
        int toRead = remaining < buffer.Length ? (int)remaining + 1 : buffer.Length;
        int read = _inner.Read(buffer[..toRead]);
        if (read > 0)
        {
            AccountChars(buffer[..read]);
        }
        else
        {
            FlushPendingSurrogate();
        }

        return read;
    }

    private void AccountChars(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
        {
            return;
        }

        long bytes = 0;
        if (_hasPendingHighSurrogate)
        {
            _hasPendingHighSurrogate = false;
            if (char.IsLowSurrogate(chars[0]))
            {
                bytes += 4;
                chars = chars[1..];
            }
            else
            {
                bytes += 3;
            }
        }

        if (!chars.IsEmpty && char.IsHighSurrogate(chars[^1]))
        {
            _hasPendingHighSurrogate = true;
            chars = chars[..^1];
        }

        if (!chars.IsEmpty)
        {
            bytes += Encoding.UTF8.GetByteCount(chars);
        }

        AccountBytes(bytes);
    }

    private void FlushPendingSurrogate()
    {
        if (_hasPendingHighSurrogate)
        {
            _hasPendingHighSurrogate = false;
            AccountBytes(3);
        }
    }

    private void AccountBytes(long byteCount)
    {
        _bytesRead += byteCount;
        ThrowIfLimitExceeded();
    }

    private void ThrowIfLimitExceeded()
    {
        long minimumTotal = _bytesRead + (_hasPendingHighSurrogate ? 3 : 0);
        if (minimumTotal > _maxBytes)
        {
            throw BoundedReadStream.CreateLimitExceededException(_maxBytes);
        }
    }
}
