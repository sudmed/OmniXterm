using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal sealed class Salsa20Cipher : IDisposable
{
    private const int StateWords = 16;
    private const int BlockBytes = 64;

    private readonly uint[] _state = new uint[StateWords];
    private readonly byte[] _block = new byte[BlockBytes];
    private int _blockOffset = BlockBytes;

    public Salsa20Cipher(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce)
    {
        if (key.Length != 32)
        {
            throw new ArgumentException("Salsa20 key must be 32 bytes.", nameof(key));
        }

        if (nonce.Length != 8)
        {
            throw new ArgumentException("Salsa20 nonce must be 8 bytes.", nameof(nonce));
        }

        _state[0] = 0x61707865;
        _state[1] = BinaryPrimitives.ReadUInt32LittleEndian(key[..4]);
        _state[2] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(4, 4));
        _state[3] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(8, 4));
        _state[4] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(12, 4));
        _state[5] = 0x3320646e;
        _state[6] = BinaryPrimitives.ReadUInt32LittleEndian(nonce[..4]);
        _state[7] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(4, 4));
        _state[8] = 0;
        _state[9] = 0;
        _state[10] = 0x79622d32;
        _state[11] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(16, 4));
        _state[12] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(20, 4));
        _state[13] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(24, 4));
        _state[14] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(28, 4));
        _state[15] = 0x6b206574;
    }

    public void XorKeystream(Span<byte> buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            if (_blockOffset == BlockBytes)
            {
                GenerateBlock();
                _blockOffset = 0;
            }

            var toXor = Math.Min(BlockBytes - _blockOffset, buffer.Length - offset);
            for (var i = 0; i < toXor; i++)
            {
                buffer[offset + i] ^= _block[_blockOffset + i];
            }

            _blockOffset += toXor;
            offset += toXor;
        }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_state.AsSpan()));
        CryptographicOperations.ZeroMemory(_block);
        _blockOffset = BlockBytes;
    }

    private void GenerateBlock()
    {
        Span<uint> x = stackalloc uint[StateWords];
        try
        {
            _state.AsSpan().CopyTo(x);
            for (var i = 0; i < 10; i++)
            {
                QuarterRound(ref x[0], ref x[4], ref x[8], ref x[12]);
                QuarterRound(ref x[5], ref x[9], ref x[13], ref x[1]);
                QuarterRound(ref x[10], ref x[14], ref x[2], ref x[6]);
                QuarterRound(ref x[15], ref x[3], ref x[7], ref x[11]);
                QuarterRound(ref x[0], ref x[1], ref x[2], ref x[3]);
                QuarterRound(ref x[5], ref x[6], ref x[7], ref x[4]);
                QuarterRound(ref x[10], ref x[11], ref x[8], ref x[9]);
                QuarterRound(ref x[15], ref x[12], ref x[13], ref x[14]);
            }

            for (var i = 0; i < StateWords; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_block.AsSpan(i * 4, 4), x[i] + _state[i]);
            }

            _state[8]++;
            if (_state[8] == 0)
            {
                _state[9]++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(x));
        }
    }

    private static void QuarterRound(ref uint y0, ref uint y1, ref uint y2, ref uint y3)
    {
        y1 ^= BitOperations.RotateLeft(y0 + y3, 7);
        y2 ^= BitOperations.RotateLeft(y1 + y0, 9);
        y3 ^= BitOperations.RotateLeft(y2 + y1, 13);
        y0 ^= BitOperations.RotateLeft(y3 + y2, 18);
    }
}
