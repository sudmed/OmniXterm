using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal static class Argon2Compression
{
    public const int BlockQwords = 128;
    public const int BlockBytes = 1024;

    public static void GenerateAddressBlock(ReadOnlySpan<ulong> zero, ReadOnlySpan<ulong> input, Span<ulong> output)
    {
        Span<ulong> temp = stackalloc ulong[BlockQwords];
        try
        {
            CompressionG(zero, input, temp, xorDestination: false);
            CompressionG(zero, temp, output, xorDestination: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(temp));
        }
    }

    public static void CompressBlock(ulong[] memory, int prevOffset, int refOffset, int currOffset, bool xorDestination)
    {
        var prev = memory.AsSpan(prevOffset * BlockQwords, BlockQwords);
        var reference = memory.AsSpan(refOffset * BlockQwords, BlockQwords);
        var dest = memory.AsSpan(currOffset * BlockQwords, BlockQwords);
        CompressionG(prev, reference, dest, xorDestination);
    }

    public static void BytesToQwords(ReadOnlySpan<byte> source, Span<ulong> dest)
    {
        for (var i = 0; i < BlockQwords; i++)
        {
            dest[i] = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(i * 8, 8));
        }
    }

    private static void CompressionG(ReadOnlySpan<ulong> x, ReadOnlySpan<ulong> y, Span<ulong> dest, bool xorDestination)
    {
        Span<ulong> r = stackalloc ulong[BlockQwords];
        Span<ulong> z = stackalloc ulong[BlockQwords];
        try
        {
            for (var i = 0; i < BlockQwords; i++)
            {
                r[i] = x[i] ^ y[i];
                z[i] = r[i];
            }

            PermuteRows(z);
            PermuteColumns(z);

            for (var i = 0; i < BlockQwords; i++)
            {
                var value = r[i] ^ z[i];
                dest[i] = xorDestination ? dest[i] ^ value : value;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(r));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(z));
        }
    }

    private static void PermuteRows(Span<ulong> z)
    {
        for (var row = 0; row < 8; row++)
        {
            var i = row * 16;
            Permute(
                ref z[i], ref z[i + 1], ref z[i + 2], ref z[i + 3],
                ref z[i + 4], ref z[i + 5], ref z[i + 6], ref z[i + 7],
                ref z[i + 8], ref z[i + 9], ref z[i + 10], ref z[i + 11],
                ref z[i + 12], ref z[i + 13], ref z[i + 14], ref z[i + 15]);
        }
    }

    private static void PermuteColumns(Span<ulong> z)
    {
        for (var col = 0; col < 8; col++)
        {
            var i = col * 2;
            Permute(
                ref z[i], ref z[i + 1], ref z[i + 16], ref z[i + 17],
                ref z[i + 32], ref z[i + 33], ref z[i + 48], ref z[i + 49],
                ref z[i + 64], ref z[i + 65], ref z[i + 80], ref z[i + 81],
                ref z[i + 96], ref z[i + 97], ref z[i + 112], ref z[i + 113]);
        }
    }

    private static void Permute(
        ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3,
        ref ulong v4, ref ulong v5, ref ulong v6, ref ulong v7,
        ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11,
        ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        G(ref v0, ref v4, ref v8, ref v12);
        G(ref v1, ref v5, ref v9, ref v13);
        G(ref v2, ref v6, ref v10, ref v14);
        G(ref v3, ref v7, ref v11, ref v15);
        G(ref v0, ref v5, ref v10, ref v15);
        G(ref v1, ref v6, ref v11, ref v12);
        G(ref v2, ref v7, ref v8, ref v13);
        G(ref v3, ref v4, ref v9, ref v14);
    }

    private static void G(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = a + b + 2UL * (uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d + 2UL * (uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + 2UL * (uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d + 2UL * (uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 63);
    }
}
