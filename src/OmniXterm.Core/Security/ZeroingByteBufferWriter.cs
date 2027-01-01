using System.Buffers;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal sealed class ZeroingByteBufferWriter : IBufferWriter<byte>, IDisposable
{
    private byte[] _buffer;
    private int _writtenCount;

    public ZeroingByteBufferWriter(int initialCapacity = 1024)
    {
        _buffer = new byte[Math.Max(256, initialCapacity)];
    }

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _writtenCount);

    public void Advance(int count)
    {
        if (count < 0 || _writtenCount + count > _buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        _writtenCount += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_writtenCount);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_writtenCount);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_buffer);
        _writtenCount = 0;
    }

    private void EnsureCapacity(int sizeHint)
    {
        var required = Math.Max(sizeHint, 1);
        if (_buffer.Length - _writtenCount >= required)
        {
            return;
        }

        var newSize = Math.Max(_buffer.Length * 2, _writtenCount + required);
        var next = new byte[newSize];
        _buffer.AsSpan(0, _writtenCount).CopyTo(next);
        CryptographicOperations.ZeroMemory(_buffer);
        _buffer = next;
    }
}
