using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace OmniXterm.Protocols.Ssh.Keys;

internal sealed record PuttyArgon2Params(
    int Type,
    int MemoryKiB,
    int Passes,
    int Parallelism,
    byte[] Salt);

internal static class PuttyPpkCrypto
{
    private const string PpkV2MacPrefix = "putty-private-key-file-mac-key";
    private const int DefaultArgon2MemoryKiB = 8192;
    private const int DefaultArgon2Passes = 13;
    private const int DefaultArgon2Parallelism = 1;

    public static void ResolveEncryptionKeys(
        int version,
        bool encrypt,
        string? passphrase,
        out PuttyArgon2Params? argon2,
        out byte[]? cipherKey,
        out byte[]? iv,
        out byte[] macKey)
    {
        argon2 = null;
        cipherKey = null;
        iv = null;

        if (version == 3)
        {
            if (encrypt)
            {
                argon2 = new PuttyArgon2Params(
                    Argon2Parameters.Argon2id,
                    DefaultArgon2MemoryKiB,
                    DefaultArgon2Passes,
                    DefaultArgon2Parallelism,
                    RandomNumberGenerator.GetBytes(16));
                SplitPpkV3Derived(DerivePpkV3KeyMaterial(passphrase!, argon2), out cipherKey, out iv, out macKey);
            }
            else
            {
                macKey = [];
            }

            return;
        }

        if (encrypt)
        {
            cipherKey = DerivePpkV2CipherKey(passphrase!);
            iv = new byte[16];
        }

        macKey = DerivePpkV2MacKey(passphrase);
    }

    public static void ResolveDecryptionKeys(
        PuttyPpkDocument doc,
        bool encrypted,
        string? passphrase,
        out byte[]? cipherKey,
        out byte[]? iv,
        out byte[] macKey)
    {
        cipherKey = null;
        iv = null;

        if (doc.Version == 3)
        {
            if (encrypted)
            {
                PuttyArgon2Params argon2 = doc.Argon2 ?? throw new FormatException("Missing Argon2 KDF headers in PPK v3 file.");
                SplitPpkV3Derived(DerivePpkV3KeyMaterial(passphrase!, argon2), out cipherKey, out iv, out macKey);
            }
            else
            {
                macKey = [];
            }

            return;
        }

        if (encrypted)
        {
            cipherKey = DerivePpkV2CipherKey(passphrase!);
            iv = new byte[16];
        }

        macKey = DerivePpkV2MacKey(passphrase);
    }

    private static void SplitPpkV3Derived(byte[] derived, out byte[] cipherKey, out byte[] iv, out byte[] macKey)
    {
        try
        {
            cipherKey = derived[..32];
            iv = derived[32..48];
            macKey = derived[48..80];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    public static byte[] DerivePpkV3KeyMaterial(string passphrase, PuttyArgon2Params argon2)
    {
        SshKeyLimits.ValidateArgon2Parameters(argon2);
        byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            Argon2Parameters parameters = new Argon2Parameters.Builder(argon2.Type)
                .WithVersion(Argon2Parameters.Version13)
                .WithMemoryAsKB(argon2.MemoryKiB)
                .WithIterations(argon2.Passes)
                .WithParallelism(argon2.Parallelism)
                .WithSalt(argon2.Salt)
                .Build();

            var generator = new Argon2BytesGenerator();
            generator.Init(parameters);
            byte[] output = new byte[80];
            generator.GenerateBytes(passBytes, output);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passBytes);
        }
    }

    public static byte[] DerivePpkV2CipherKey(string passphrase)
    {
        byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
        byte[] part0 = new byte[20];
        byte[] part1 = new byte[20];
        Span<byte> counter = stackalloc byte[4];
        try
        {
            HashSha1WithPrefix(0, passBytes, counter, part0);
            HashSha1WithPrefix(1, passBytes, counter, part1);

            byte[] key = new byte[32];
            Buffer.BlockCopy(part0, 0, key, 0, 20);
            Buffer.BlockCopy(part1, 0, key, 20, 12);
            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passBytes);
            CryptographicOperations.ZeroMemory(part0);
            CryptographicOperations.ZeroMemory(part1);
        }
    }

    public static byte[] DerivePpkV2MacKey(string? passphrase)
    {
        var digest = new Sha1Digest();
        byte[] prefix = Encoding.ASCII.GetBytes(PpkV2MacPrefix);
        digest.BlockUpdate(prefix, 0, prefix.Length);

        if (!string.IsNullOrEmpty(passphrase))
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
            try
            {
                digest.BlockUpdate(passBytes, 0, passBytes.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passBytes);
            }
        }

        byte[] output = new byte[digest.GetDigestSize()];
        digest.DoFinal(output, 0);
        return output;
    }

    public static byte[] ComputeHmacSha256(byte[] key, byte[] data) =>
        ComputeHmac(new Sha256Digest(), key, data);

    public static byte[] ComputeHmacSha1(byte[] key, byte[] data) =>
        ComputeHmac(new Sha1Digest(), key, data);

    public static byte[] ApplyAes256Cbc(bool encrypt, byte[] key, byte[] iv, byte[] input)
    {
        if (input.Length % 16 != 0)
        {
            throw new FormatException("Encrypted PuTTY private key block is not 16-byte aligned.");
        }

        var cipher = new CbcBlockCipher(new AesEngine());
        cipher.Init(encrypt, new ParametersWithIV(new KeyParameter(key), iv));
        byte[] output = new byte[input.Length];
        for (int offset = 0; offset < input.Length; offset += 16)
        {
            cipher.ProcessBlock(input, offset, output, offset);
        }

        return output;
    }

    public static byte[] BuildMacData(
        string algorithm,
        string encryption,
        string comment,
        byte[] publicBlob,
        byte[] privateBlob)
    {
        using var writer = new SshWireWriter();
        writer.WriteUtf8String(algorithm);
        writer.WriteUtf8String(encryption);
        writer.WriteUtf8String(comment);
        writer.WriteString(publicBlob);
        writer.WriteString(privateBlob);
        return writer.ToArray();
    }

    private static byte[] ComputeHmac(IDigest digest, byte[] key, byte[] data)
    {
        var hmac = new HMac(digest);
        hmac.Init(new KeyParameter(key));
        hmac.BlockUpdate(data, 0, data.Length);
        byte[] result = new byte[hmac.GetMacSize()];
        hmac.DoFinal(result, 0);
        return result;
    }

    private static void HashSha1WithPrefix(uint index, byte[] passBytes, Span<byte> counter, byte[] destination)
    {
        BinaryPrimitives.WriteUInt32BigEndian(counter, index);
        var digest = new Sha1Digest();
        digest.BlockUpdate(counter);
        digest.BlockUpdate(passBytes, 0, passBytes.Length);
        digest.DoFinal(destination, 0);
    }
}
