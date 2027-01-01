using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OmniXterm.Core.Security;

internal enum Argon2Kind : uint
{
    Argon2d = 0,
    Argon2id = 2,
}

internal static class Argon2id
{
    public const int MaxMemoryKiB = 524_288;
    public const int MaxIterations = 64;
    public const int MaxParallelism = 64;

    private const uint Version = 0x13;
    private const int BlockQwords = Argon2Compression.BlockQwords;
    private const int BlockBytes = Argon2Compression.BlockBytes;
    private const int SyncPoints = 4;

    public static void DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int memoryKiB,
        int iterations,
        int parallelism,
        Span<byte> destination,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default) =>
        DeriveKey(
            Argon2Kind.Argon2id,
            password,
            salt,
            memoryKiB,
            iterations,
            parallelism,
            destination,
            secret,
            associatedData);

    public static void DeriveKey(
        Argon2Kind kind,
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int memoryKiB,
        int iterations,
        int parallelism,
        Span<byte> destination,
        ReadOnlySpan<byte> secret = default,
        ReadOnlySpan<byte> associatedData = default)
    {
        ValidateParameters(memoryKiB, iterations, parallelism, destination.Length);

        var segmentLength = memoryKiB / (SyncPoints * parallelism);
        var laneLength = checked(segmentLength * SyncPoints);
        var totalBlocks = checked(laneLength * parallelism);
        var memory = new ulong[checked(totalBlocks * BlockQwords)];
        Span<byte> h0 = stackalloc byte[Blake2b.MaxDigestSize];
        try
        {
            ComputeInitialHash(kind, password, salt, secret, associatedData, memoryKiB, iterations, parallelism, destination.Length, h0);
            InitializeFirstBlocks(memory, h0, laneLength, parallelism);
            FillMemoryBlocks(kind, memory, segmentLength, laneLength, totalBlocks, iterations, parallelism);
            FinalizeHash(memory, laneLength, parallelism, destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(h0);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(memory.AsSpan()));
        }
    }

    internal static bool AreKdfParametersValid(int memoryKiB, int iterations, int parallelism) =>
        parallelism is >= 1 and <= MaxParallelism &&
        iterations is >= 1 and <= MaxIterations &&
        memoryKiB >= 8L * parallelism &&
        memoryKiB <= MaxMemoryKiB;

    private static void ValidateParameters(int memoryKiB, int iterations, int parallelism, int outputLength)
    {
        if (parallelism is < 1 or > MaxParallelism)
        {
            throw new ArgumentOutOfRangeException(nameof(parallelism));
        }

        if (iterations is < 1 or > MaxIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations));
        }

        if (memoryKiB < 8L * parallelism || memoryKiB > MaxMemoryKiB)
        {
            throw new ArgumentOutOfRangeException(nameof(memoryKiB));
        }

        if (outputLength < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        }
    }

    private static void ComputeInitialHash(
        Argon2Kind kind,
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        int memoryKiB,
        int iterations,
        int parallelism,
        int outputLength,
        Span<byte> h0)
    {
        Span<byte> intBuf = stackalloc byte[4];
        var state = new Blake2b.State(Blake2b.MaxDigestSize);
        try
        {
            WriteInt32(ref state, intBuf, (uint)parallelism);
            WriteInt32(ref state, intBuf, (uint)outputLength);
            WriteInt32(ref state, intBuf, (uint)memoryKiB);
            WriteInt32(ref state, intBuf, (uint)iterations);
            WriteInt32(ref state, intBuf, Version);
            WriteInt32(ref state, intBuf, (uint)kind);
            WriteLengthPrefixed(ref state, intBuf, password);
            WriteLengthPrefixed(ref state, intBuf, salt);
            WriteLengthPrefixed(ref state, intBuf, secret);
            WriteLengthPrefixed(ref state, intBuf, associatedData);
            state.Final(h0);
        }
        finally
        {
            state.Dispose();
        }
    }

    private static void WriteInt32(ref Blake2b.State state, Span<byte> buf, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        state.Update(buf);
    }

    private static void WriteLengthPrefixed(ref Blake2b.State state, Span<byte> buf, ReadOnlySpan<byte> data)
    {
        WriteInt32(ref state, buf, (uint)data.Length);
        if (!data.IsEmpty)
        {
            state.Update(data);
        }
    }

    private static void InitializeFirstBlocks(ulong[] memory, ReadOnlySpan<byte> h0, int laneLength, int parallelism)
    {
        Span<byte> seed = stackalloc byte[Blake2b.MaxDigestSize + 8];
        Span<byte> blockBytes = stackalloc byte[BlockBytes];
        try
        {
            h0.CopyTo(seed);
            for (var lane = 0; lane < parallelism; lane++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(seed.Slice(Blake2b.MaxDigestSize + 4, 4), (uint)lane);
                for (uint blockIndex = 0; blockIndex < 2; blockIndex++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(seed.Slice(Blake2b.MaxDigestSize, 4), blockIndex);
                    Blake2b.ComputeLong(seed, blockBytes);
                    var dest = memory.AsSpan((lane * laneLength + (int)blockIndex) * BlockQwords, BlockQwords);
                    Argon2Compression.BytesToQwords(blockBytes, dest);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(blockBytes);
        }
    }

    private static void FillMemoryBlocks(
        Argon2Kind kind,
        ulong[] memory,
        int segmentLength,
        int laneLength,
        int totalBlocks,
        int iterations,
        int parallelism)
    {
        for (var pass = 0; pass < iterations; pass++)
        {
            for (var slice = 0; slice < SyncPoints; slice++)
            {
                if (parallelism == 1)
                {
                    ProcessSegment(kind, memory, pass, slice, 0, segmentLength, laneLength, totalBlocks, iterations, parallelism);
                }
                else
                {
                    Parallel.For(0, parallelism, lane =>
                        ProcessSegment(kind, memory, pass, slice, lane, segmentLength, laneLength, totalBlocks, iterations, parallelism));
                }
            }
        }
    }

    private static void ProcessSegment(
        Argon2Kind kind,
        ulong[] memory,
        int pass,
        int slice,
        int lane,
        int segmentLength,
        int laneLength,
        int totalBlocks,
        int iterations,
        int parallelism)
    {
        var dataIndependent = kind == Argon2Kind.Argon2id && pass == 0 && slice < 2;
        var startingIndex = (pass == 0 && slice == 0) ? 2 : 0;
        var currOffset = lane * laneLength + slice * segmentLength + startingIndex;
        var prevOffset = (currOffset % laneLength == 0) ? (currOffset + laneLength - 1) : (currOffset - 1);

        Span<ulong> addrInput = stackalloc ulong[BlockQwords];
        Span<ulong> addrBlock = stackalloc ulong[BlockQwords];
        Span<ulong> zero = stackalloc ulong[BlockQwords];
        try
        {
            if (dataIndependent)
            {
                InitAddressInput(kind, addrInput, pass, lane, slice, totalBlocks, iterations);
            }

            for (var index = startingIndex; index < segmentLength; index++)
            {
                if (dataIndependent && (index == startingIndex || index % BlockQwords == 0))
                {
                    addrInput[6]++;
                    Argon2Compression.GenerateAddressBlock(zero, addrInput, addrBlock);
                }

                var j = dataIndependent ? addrBlock[index % BlockQwords] : memory[prevOffset * BlockQwords];
                var refLane = (pass == 0 && slice == 0) ? lane : (int)((uint)(j >> 32) % (uint)parallelism);
                var refIndex = MapReferenceIndex(pass, slice, index, lane, refLane, (uint)j, segmentLength, laneLength);
                Argon2Compression.CompressBlock(memory, prevOffset, refLane * laneLength + refIndex, currOffset, pass > 0);
                prevOffset = currOffset++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(addrInput));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(addrBlock));
        }
    }

    private static void InitAddressInput(Argon2Kind kind, Span<ulong> addrInput, int pass, int lane, int slice, int totalBlocks, int iterations)
    {
        addrInput[0] = (ulong)pass;
        addrInput[1] = (ulong)lane;
        addrInput[2] = (ulong)slice;
        addrInput[3] = (ulong)totalBlocks;
        addrInput[4] = (ulong)iterations;
        addrInput[5] = (uint)kind;
    }

    private static int MapReferenceIndex(
        int pass,
        int slice,
        int index,
        int currentLane,
        int refLane,
        uint pseudoRand,
        int segmentLength,
        int laneLength)
    {
        ulong referenceAreaSize;
        if (pass == 0)
        {
            referenceAreaSize = slice == 0
                ? (ulong)(index - 1)
                : refLane == currentLane
                    ? (ulong)(slice * segmentLength + index - 1)
                    : (ulong)(slice * segmentLength - (index == 0 ? 1 : 0));
        }
        else
        {
            referenceAreaSize = refLane == currentLane
                ? (ulong)(laneLength - segmentLength + index - 1)
                : (ulong)(laneLength - segmentLength - (index == 0 ? 1 : 0));
        }

        var x = ((ulong)pseudoRand * pseudoRand) >> 32;
        var y = (referenceAreaSize * x) >> 32;
        var zz = referenceAreaSize - 1 - y;
        var startPosition = (pass == 0 || slice == SyncPoints - 1) ? 0 : (slice + 1) * segmentLength;
        return (int)(((ulong)startPosition + zz) % (ulong)laneLength);
    }

    private static void FinalizeHash(ulong[] memory, int laneLength, int parallelism, Span<byte> destination)
    {
        Span<ulong> finalBlock = stackalloc ulong[BlockQwords];
        Span<byte> finalBytes = stackalloc byte[BlockBytes];
        try
        {
            memory.AsSpan((laneLength - 1) * BlockQwords, BlockQwords).CopyTo(finalBlock);
            for (var lane = 1; lane < parallelism; lane++)
            {
                var laneEnd = memory.AsSpan((lane * laneLength + laneLength - 1) * BlockQwords, BlockQwords);
                for (var i = 0; i < BlockQwords; i++)
                {
                    finalBlock[i] ^= laneEnd[i];
                }
            }

            for (var i = 0; i < BlockQwords; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(finalBytes.Slice(i * 8, 8), finalBlock[i]);
            }

            Blake2b.ComputeLong(finalBytes, destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(finalBlock));
            CryptographicOperations.ZeroMemory(finalBytes);
        }
    }
}
