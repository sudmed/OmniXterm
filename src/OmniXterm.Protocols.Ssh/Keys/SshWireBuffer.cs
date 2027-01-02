using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Math;

namespace OmniXterm.Protocols.Ssh.Keys;

internal sealed class SshWireWriter : IDisposable
{
    private readonly MemoryStream _stream = new();
    private bool _disposed;

    public void WriteByte(byte value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stream.WriteByte(value);
    }

    public void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stream.Write(bytes);
    }

    public void WriteUInt32(uint value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        _stream.Write(buf);
    }

    public void WriteString(ReadOnlySpan<byte> data)
    {
        WriteUInt32((uint)data.Length);
        WriteRaw(data);
    }

    public void WriteUtf8String(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteString(bytes);
    }

    public void WriteMpint(BigInteger value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.SignValue == 0)
        {
            WriteUInt32(0);
            return;
        }

        byte[] raw = value.ToByteArray();
        try
        {
            WriteString(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _stream.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_stream.TryGetBuffer(out ArraySegment<byte> segment) && segment.Array is not null)
        {
            CryptographicOperations.ZeroMemory(segment.Array.AsSpan(0, segment.Array.Length));
        }

        _stream.Dispose();
    }
}

internal ref struct SshWireReader
{
    private const int MaxReasonableStringLength = 1024 * 1024;
    private readonly ReadOnlySpan<byte> _data;
    private int _offset;

    public SshWireReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _offset = 0;
    }

    public int Remaining => _data.Length - _offset;

    public byte ReadByte()
    {
        EnsureAvailable(1);
        return _data[_offset++];
    }

    public uint ReadUInt32()
    {
        EnsureAvailable(4);
        uint value = BinaryPrimitives.ReadUInt32BigEndian(_data.Slice(_offset, 4));
        _offset += 4;
        return value;
    }

    public ReadOnlySpan<byte> ReadRawSpan(int length)
    {
        if (length < 0)
        {
            throw new FormatException("SSH wire length cannot be negative.");
        }

        EnsureAvailable(length);
        ReadOnlySpan<byte> slice = _data.Slice(_offset, length);
        _offset += length;
        return slice;
    }

    public byte[] ReadStringBytes()
    {
        uint len = ReadUInt32();
        if (len > MaxReasonableStringLength)
        {
            throw new FormatException($"SSH wire string length {len} exceeds maximum limit.");
        }

        return ReadRawSpan((int)len).ToArray();
    }

    public ReadOnlySpan<byte> ReadStringSpan()
    {
        uint len = ReadUInt32();
        if (len > MaxReasonableStringLength)
        {
            throw new FormatException($"SSH wire string length {len} exceeds maximum limit.");
        }

        return ReadRawSpan((int)len);
    }

    public string ReadUtf8String() => Encoding.UTF8.GetString(ReadStringSpan());

    public BigInteger ReadMpint()
    {
        ReadOnlySpan<byte> bytes = ReadStringSpan();
        if (bytes.IsEmpty)
        {
            return BigInteger.Zero;
        }

        return new BigInteger(bytes.ToArray());
    }

    private void EnsureAvailable(int count)
    {
        if (count > _data.Length - _offset)
        {
            throw new FormatException("Unexpected end of SSH wire data.");
        }
    }
}
