using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal static class Blake2b
{
    public const int MaxDigestSize = 64;
    private const int BlockSize = 128;

    private static ReadOnlySpan<ulong> Iv =>
    [
        0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL,
        0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
        0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL,
        0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL,
    ];

    private static readonly byte[] Sigma =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
        11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
        7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
        9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
        2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
        12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
        13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
        6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
        10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
    ];

    public static void ComputeLong(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.IsEmpty)
        {
            return;
        }

        Span<byte> lengthPrefix = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(lengthPrefix, (uint)output.Length);

        if (output.Length <= MaxDigestSize)
        {
            ComputePrefixedHash(lengthPrefix, input, output);
            return;
        }

        ComputeLongMultiBlock(lengthPrefix, input, output);
    }

    private static void ComputePrefixedHash(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var hasher = new State(output.Length);
        try
        {
            hasher.Update(prefix);
            hasher.Update(input);
            hasher.Final(output);
        }
        finally
        {
            hasher.Dispose();
        }
    }

    private static void ComputeLongMultiBlock(ReadOnlySpan<byte> lengthPrefix, ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> v = stackalloc byte[MaxDigestSize];
        try
        {
            ComputePrefixedHash(lengthPrefix, input, v);
            v[..32].CopyTo(output);
            var offset = 32;
            while (output.Length - offset > MaxDigestSize)
            {
                ComputeHash(v, v);
                v[..32].CopyTo(output[offset..]);
                offset += 32;
            }

            ComputeHash(v, output[offset..]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(v);
        }
    }

    public static void ComputeHash(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var hasher = new State(output.Length);
        try
        {
            hasher.Update(input);
            hasher.Final(output);
        }
        finally
        {
            hasher.Dispose();
        }
    }

    public struct State : IDisposable
    {
        private readonly int _outputLength;
        private readonly byte[] _buffer;
        private readonly ulong[] _h;
        private int _bufferPos;
        private ulong _totalBytesLow;
        private ulong _totalBytesHigh;

        public State(int outputLength)
        {
            if (outputLength is < 1 or > MaxDigestSize)
            {
                throw new ArgumentOutOfRangeException(nameof(outputLength));
            }

            _outputLength = outputLength;
            _buffer = new byte[BlockSize];
            _h = new ulong[8];
            Iv.CopyTo(_h);
            _h[0] ^= 0x01010000UL ^ (uint)outputLength;
            _bufferPos = 0;
            _totalBytesLow = 0;
            _totalBytesHigh = 0;
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            var offset = 0;
            while (offset < data.Length)
            {
                if (_bufferPos == BlockSize)
                {
                    IncrementCounter(BlockSize);
                    Compress(_buffer, isLast: false);
                    _bufferPos = 0;
                }

                var toCopy = Math.Min(BlockSize - _bufferPos, data.Length - offset);
                data.Slice(offset, toCopy).CopyTo(_buffer.AsSpan(_bufferPos));
                _bufferPos += toCopy;
                offset += toCopy;
            }
        }

        public void Final(Span<byte> output)
        {
            if (output.Length != _outputLength)
            {
                throw new ArgumentException("Output buffer length mismatch.", nameof(output));
            }

            IncrementCounter((ulong)_bufferPos);
            _buffer.AsSpan(_bufferPos).Clear();
            Compress(_buffer, isLast: true);

            Span<byte> digest = stackalloc byte[MaxDigestSize];
            try
            {
                for (var i = 0; i < 8; i++)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(digest.Slice(i * 8, 8), _h[i]);
                }

                digest[.._outputLength].CopyTo(output);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(digest);
            }
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_buffer);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_h.AsSpan()));
        }

        private void IncrementCounter(ulong count)
        {
            _totalBytesLow += count;
            if (_totalBytesLow < count)
            {
                _totalBytesHigh++;
            }
        }

        private void Compress(ReadOnlySpan<byte> block, bool isLast)
        {
            Span<ulong> v = stackalloc ulong[16];
            Span<ulong> m = stackalloc ulong[16];
            try
            {
                _h.AsSpan().CopyTo(v[..8]);
                Iv.CopyTo(v[8..]);
                v[12] ^= _totalBytesLow;
                v[13] ^= _totalBytesHigh;
                if (isLast)
                {
                    v[14] = ~v[14];
                }

                for (var i = 0; i < 16; i++)
                {
                    m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(i * 8, 8));
                }

                RunRounds(v, m);

                for (var i = 0; i < 8; i++)
                {
                    _h[i] ^= v[i] ^ v[i + 8];
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(v));
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(m));
            }
        }

        private static void RunRounds(Span<ulong> v, ReadOnlySpan<ulong> m)
        {
            for (var r = 0; r < 12; r++)
            {
                var s = Sigma.AsSpan(r * 16, 16);
                Mix(v, 0, 4, 8, 12, m[s[0]], m[s[1]]);
                Mix(v, 1, 5, 9, 13, m[s[2]], m[s[3]]);
                Mix(v, 2, 6, 10, 14, m[s[4]], m[s[5]]);
                Mix(v, 3, 7, 11, 15, m[s[6]], m[s[7]]);
                Mix(v, 0, 5, 10, 15, m[s[8]], m[s[9]]);
                Mix(v, 1, 6, 11, 12, m[s[10]], m[s[11]]);
                Mix(v, 2, 7, 8, 13, m[s[12]], m[s[13]]);
                Mix(v, 3, 4, 9, 14, m[s[14]], m[s[15]]);
            }
        }

        private static void Mix(Span<ulong> v, int a, int b, int c, int d, ulong x, ulong y)
        {
            v[a] += v[b] + x;
            v[d] = BitOperations.RotateRight(v[d] ^ v[a], 32);
            v[c] += v[d];
            v[b] = BitOperations.RotateRight(v[b] ^ v[c], 24);
            v[a] += v[b] + y;
            v[d] = BitOperations.RotateRight(v[d] ^ v[a], 16);
            v[c] += v[d];
            v[b] = BitOperations.RotateRight(v[b] ^ v[c], 63);
        }
    }
}
