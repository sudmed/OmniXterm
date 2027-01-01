using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal sealed class ChaCha20Cipher : IDisposable
{
    private const int StateWords = 16;
    private const int BlockBytes = 64;

    private readonly uint[] _state = new uint[StateWords];
    private readonly byte[] _block = new byte[BlockBytes];
    private int _blockOffset = BlockBytes;

    public ChaCha20Cipher(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, uint initialCounter = 0)
    {
        if (key.Length != 32)
        {
            throw new ArgumentException("ChaCha20 key must be 32 bytes.", nameof(key));
        }

        if (nonce.Length != 12)
        {
            throw new ArgumentException("ChaCha20 nonce must be 12 bytes.", nameof(nonce));
        }

        _state[0] = 0x61707865;
        _state[1] = 0x3320646e;
        _state[2] = 0x79622d32;
        _state[3] = 0x6b206574;

        for (var i = 0; i < 8; i++)
        {
            _state[4 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
        }

        _state[12] = initialCounter;
        _state[13] = BinaryPrimitives.ReadUInt32LittleEndian(nonce[..4]);
        _state[14] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(4, 4));
        _state[15] = BinaryPrimitives.ReadUInt32LittleEndian(nonce.Slice(8, 4));
    }

    public static void Transform(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        Span<byte> output,
        uint initialCounter = 0)
    {
        if (output.Length < input.Length)
        {
            throw new ArgumentException("Output span is smaller than input.", nameof(output));
        }

        using var cipher = new ChaCha20Cipher(key, nonce, initialCounter);
        input.CopyTo(output);
        cipher.XorKeystream(output[..input.Length]);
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
        Span<uint> working = stackalloc uint[StateWords];
        try
        {
            _state.AsSpan().CopyTo(working);
            for (var i = 0; i < 10; i++)
            {
                QuarterRound(working, 0, 4, 8, 12);
                QuarterRound(working, 1, 5, 9, 13);
                QuarterRound(working, 2, 6, 10, 14);
                QuarterRound(working, 3, 7, 11, 15);
                QuarterRound(working, 0, 5, 10, 15);
                QuarterRound(working, 1, 6, 11, 12);
                QuarterRound(working, 2, 7, 8, 13);
                QuarterRound(working, 3, 4, 9, 14);
            }

            for (var i = 0; i < StateWords; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_block.AsSpan(i * 4, 4), working[i] + _state[i]);
            }

            _state[12]++;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(working));
        }
    }

    private static void QuarterRound(Span<uint> x, int a, int b, int c, int d)
    {
        x[a] += x[b];
        x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 16);
        x[c] += x[d];
        x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 12);
        x[a] += x[b];
        x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 8);
        x[c] += x[d];
        x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 7);
    }
}
