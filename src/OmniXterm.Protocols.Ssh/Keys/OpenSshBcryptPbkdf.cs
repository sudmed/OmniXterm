using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.Protocols.Ssh.Keys;

/// <summary>
/// Clean-room implementation of OpenBSD/OpenSSH bcrypt_pbkdf (used by OpenSSH PROTOCOL.key).
/// </summary>
internal static class OpenSshBcryptPbkdf
{
    private const int HashBlockSize = 32;
    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes("OxychromaticBlowfishSwatDynamite");

    public static byte[] DeriveKey(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, uint rounds, int keyLength)
    {
        SshKeyLimits.ValidateBcryptParameters(salt.Length, rounds);
        if (keyLength is <= 0 or > 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(keyLength), "Key length must be between 1 and 1024 bytes.");
        }

        byte[] output = new byte[keyLength];
        byte[] sha2Pass = SHA512.HashData(password);
        byte[] saltWithCount = new byte[salt.Length + 4];
        byte[] sha2Salt = new byte[64];
        byte[] blockOut = new byte[HashBlockSize];
        byte[] tmpOut = new byte[HashBlockSize];
        var state = new EksBlowfishState();

        try
        {
            salt.CopyTo(saltWithCount);
            int stride = (keyLength + HashBlockSize - 1) / HashBlockSize;
            for (int count = 1; count <= stride; count++)
            {
                ComputeStrideBlock(state, sha2Pass, saltWithCount, salt.Length, (uint)count, rounds, sha2Salt, blockOut, tmpOut);
                InterleaveStride(output, blockOut, stride, count);
            }

            return output;
        }
        finally
        {
            state.ZeroMemory();
            CryptographicOperations.ZeroMemory(sha2Pass);
            CryptographicOperations.ZeroMemory(saltWithCount);
            CryptographicOperations.ZeroMemory(sha2Salt);
            CryptographicOperations.ZeroMemory(blockOut);
            CryptographicOperations.ZeroMemory(tmpOut);
        }
    }

    private static void ComputeStrideBlock(
        EksBlowfishState state,
        byte[] sha2Pass,
        byte[] saltWithCount,
        int saltLen,
        uint count,
        uint rounds,
        byte[] sha2Salt,
        byte[] blockOut,
        byte[] tmpOut)
    {
        BinaryPrimitives.WriteUInt32BigEndian(saltWithCount.AsSpan(saltLen, 4), count);
        SHA512.HashData(saltWithCount, sha2Salt);
        BcryptHash(state, sha2Pass, sha2Salt, tmpOut);
        tmpOut.CopyTo(blockOut, 0);

        for (uint r = 1; r < rounds; r++)
        {
            SHA512.HashData(tmpOut, sha2Salt);
            BcryptHash(state, sha2Pass, sha2Salt, tmpOut);
            for (int i = 0; i < HashBlockSize; i++)
            {
                blockOut[i] ^= tmpOut[i];
            }
        }
    }

    private static void InterleaveStride(byte[] output, byte[] blockOut, int stride, int count)
    {
        for (int i = 0; i < HashBlockSize; i++)
        {
            int dest = (i * stride) + (count - 1);
            if (dest < output.Length)
            {
                output[dest] = blockOut[i];
            }
        }
    }

    private static void BcryptHash(EksBlowfishState state, ReadOnlySpan<byte> sha2Pass, ReadOnlySpan<byte> sha2Salt, Span<byte> output)
    {
        state.Init();
        state.ExpandState(sha2Salt, sha2Pass);
        for (int i = 0; i < 64; i++)
        {
            state.ExpandKey(sha2Salt);
            state.ExpandKey(sha2Pass);
        }

        Span<uint> cdata = stackalloc uint[8];
        for (int i = 0; i < 8; i++)
        {
            cdata[i] = BinaryPrimitives.ReadUInt32BigEndian(MagicBytes.AsSpan(i * 4, 4));
        }

        for (int i = 0; i < 64; i++)
        {
            for (int block = 0; block < 8; block += 2)
            {
                state.Encipher(ref cdata[block], ref cdata[block + 1]);
            }
        }

        for (int i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(i * 4, 4), cdata[i]);
        }

        cdata.Clear();
    }

    private sealed class EksBlowfishState
    {
        private readonly uint[] _p = new uint[18];
        private readonly uint[] _s0 = new uint[256];
        private readonly uint[] _s1 = new uint[256];
        private readonly uint[] _s2 = new uint[256];
        private readonly uint[] _s3 = new uint[256];

        public void Init()
        {
            EksBlowfishTables.InitialP.CopyTo(_p, 0);
            EksBlowfishTables.InitialS0.CopyTo(_s0, 0);
            EksBlowfishTables.InitialS1.CopyTo(_s1, 0);
            EksBlowfishTables.InitialS2.CopyTo(_s2, 0);
            EksBlowfishTables.InitialS3.CopyTo(_s3, 0);
        }

        public void ExpandState(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
        {
            int keyOffset = 0;
            for (int i = 0; i < 18; i++)
            {
                _p[i] ^= StreamToWord(key, ref keyOffset);
            }

            int dataOffset = 0;
            uint l = 0;
            uint r = 0;
            for (int i = 0; i < 18; i += 2)
            {
                l ^= StreamToWord(data, ref dataOffset);
                r ^= StreamToWord(data, ref dataOffset);
                Encipher(ref l, ref r);
                _p[i] = l;
                _p[i + 1] = r;
            }

            ExpandSBox(_s0, data, ref dataOffset, ref l, ref r);
            ExpandSBox(_s1, data, ref dataOffset, ref l, ref r);
            ExpandSBox(_s2, data, ref dataOffset, ref l, ref r);
            ExpandSBox(_s3, data, ref dataOffset, ref l, ref r);
        }

        public void ExpandKey(ReadOnlySpan<byte> key)
        {
            int keyOffset = 0;
            for (int i = 0; i < 18; i++)
            {
                _p[i] ^= StreamToWord(key, ref keyOffset);
            }

            uint l = 0;
            uint r = 0;
            for (int i = 0; i < 18; i += 2)
            {
                Encipher(ref l, ref r);
                _p[i] = l;
                _p[i + 1] = r;
            }

            ExpandSBoxKey(_s0, ref l, ref r);
            ExpandSBoxKey(_s1, ref l, ref r);
            ExpandSBoxKey(_s2, ref l, ref r);
            ExpandSBoxKey(_s3, ref l, ref r);
        }

        public void Encipher(ref uint xl, ref uint xr)
        {
            uint l = xl;
            uint r = xr;
            l ^= _p[0];
            for (int i = 1; i < 17; i += 2)
            {
                r ^= F(l) ^ _p[i];
                l ^= F(r) ^ _p[i + 1];
            }

            r ^= _p[17];
            xl = r;
            xr = l;
        }

        public void ZeroMemory()
        {
            Array.Clear(_p);
            Array.Clear(_s0);
            Array.Clear(_s1);
            Array.Clear(_s2);
            Array.Clear(_s3);
        }

        private uint F(uint x)
        {
            uint a = _s0[(x >> 24) & 0xFF];
            uint b = _s1[(x >> 16) & 0xFF];
            uint c = _s2[(x >> 8) & 0xFF];
            uint d = _s3[x & 0xFF];
            return ((a + b) ^ c) + d;
        }

        private void ExpandSBox(uint[] sbox, ReadOnlySpan<byte> data, ref int dataOffset, ref uint l, ref uint r)
        {
            for (int i = 0; i < 256; i += 2)
            {
                l ^= StreamToWord(data, ref dataOffset);
                r ^= StreamToWord(data, ref dataOffset);
                Encipher(ref l, ref r);
                sbox[i] = l;
                sbox[i + 1] = r;
            }
        }

        private void ExpandSBoxKey(uint[] sbox, ref uint l, ref uint r)
        {
            for (int i = 0; i < 256; i += 2)
            {
                Encipher(ref l, ref r);
                sbox[i] = l;
                sbox[i + 1] = r;
            }
        }

        private static uint StreamToWord(ReadOnlySpan<byte> data, ref int offset)
        {
            uint word = 0;
            for (int i = 0; i < 4; i++)
            {
                word = (word << 8) | data[offset];
                offset = (offset + 1) % data.Length;
            }

            return word;
        }
    }
}
