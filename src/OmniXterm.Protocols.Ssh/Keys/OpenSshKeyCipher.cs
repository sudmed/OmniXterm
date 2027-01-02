using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class OpenSshKeyCipher
{
    public const string BeginMarker = "-----BEGIN OPENSSH PRIVATE KEY-----";
    public const string EndMarker = "-----END OPENSSH PRIVATE KEY-----";

    public static byte[] DecryptSection(
        string cipherName,
        string kdfName,
        byte[] kdfOptions,
        byte[] encrypted,
        byte[]? gcmTag,
        string? passphrase)
    {
        if (cipherName == "none" && kdfName == "none")
        {
            return encrypted.ToArray();
        }

        (byte[] salt, uint rounds) = ParseAndValidateBcryptOptions(kdfName, kdfOptions, passphrase);
        (int keyLen, int ivLen, string mode) = ResolveCipherSpec(cipherName);
        return DeriveAndApplyCipher(mode, encrypt: false, passphrase!, salt, rounds, keyLen, ivLen, encrypted, gcmTag);
    }

    public static byte[] EncryptSection(byte[] plain, string passphrase, byte[] salt, uint rounds)
    {
        SshKeyLimits.ValidateBcryptParameters(salt.Length, rounds);
        return DeriveAndApplyCipher("ctr", encrypt: true, passphrase, salt, rounds, 32, 16, plain, gcmTag: null);
    }

    public static byte[] BuildBcryptKdfOptions(byte[] salt, uint rounds)
    {
        using var writer = new SshWireWriter();
        writer.WriteString(salt);
        writer.WriteUInt32(rounds);
        return writer.ToArray();
    }

    public static string FormatArmor(byte[] data)
    {
        string b64 = Convert.ToBase64String(data);
        var sb = new StringBuilder(b64.Length + 128);
        sb.Append(BeginMarker).Append('\n');
        for (int i = 0; i < b64.Length; i += 70)
        {
            int len = Math.Min(70, b64.Length - i);
            sb.Append(b64, i, len).Append('\n');
        }

        sb.Append(EndMarker).Append('\n');
        return sb.ToString();
    }

    public static byte[] DecodeArmor(string pemText)
    {
        int start = pemText.IndexOf(BeginMarker, StringComparison.Ordinal);
        int end = pemText.IndexOf(EndMarker, StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            throw new FormatException("Missing OpenSSH private key PEM header/footer.");
        }

        string body = pemText[(start + BeginMarker.Length)..end];
        var sb = new StringBuilder(body.Length);
        foreach (char c in body)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }

        return Convert.FromBase64String(sb.ToString());
    }

    private static (byte[] Salt, uint Rounds) ParseAndValidateBcryptOptions(
        string kdfName,
        byte[] kdfOptions,
        string? passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            throw new CryptographicException("Private key is encrypted and requires a passphrase.");
        }

        if (kdfName != "bcrypt")
        {
            throw new NotSupportedException($"Unsupported OpenSSH KDF '{kdfName}'.");
        }

        var kdfReader = new SshWireReader(kdfOptions);
        byte[] salt = kdfReader.ReadStringBytes();
        uint rounds = kdfReader.ReadUInt32();
        SshKeyLimits.ValidateBcryptParameters(salt.Length, rounds);
        return (salt, rounds);
    }

    private static byte[] DeriveAndApplyCipher(
        string mode,
        bool encrypt,
        string passphrase,
        byte[] salt,
        uint rounds,
        int keyLen,
        int ivLen,
        byte[] input,
        byte[]? gcmTag)
    {
        byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
        byte[] derived = [];
        byte[] key = [];
        byte[] iv = [];
        try
        {
            derived = OpenSshBcryptPbkdf.DeriveKey(passBytes, salt, rounds, keyLen + ivLen);
            key = derived[..keyLen];
            iv = derived[keyLen..(keyLen + ivLen)];
            return ApplyCipher(mode, encrypt, key, iv, input, gcmTag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passBytes);
            CryptographicOperations.ZeroMemory(derived);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(iv);
        }
    }

    private static (int KeyLen, int IvLen, string Mode) ResolveCipherSpec(string cipherName) => cipherName switch
    {
        "aes256-ctr" => (32, 16, "ctr"),
        "aes192-ctr" => (24, 16, "ctr"),
        "aes128-ctr" => (16, 16, "ctr"),
        "aes256-cbc" => (32, 16, "cbc"),
        "aes128-cbc" => (16, 16, "cbc"),
        "aes256-gcm@openssh.com" => (32, 12, "gcm"),
        "aes128-gcm@openssh.com" => (16, 12, "gcm"),
        _ => throw new NotSupportedException($"Unsupported OpenSSH private key cipher '{cipherName}'."),
    };

    private static byte[] ApplyCipher(string mode, bool encrypt, byte[] key, byte[] iv, byte[] input, byte[]? gcmTag)
    {
        if (mode == "gcm")
        {
            return DecryptAesGcm(key, iv, input, gcmTag ?? throw new FormatException("Missing AES-GCM authentication tag."));
        }

        IBlockCipherMode cipher = mode == "ctr"
            ? new SicBlockCipher(new AesEngine())
            : new CbcBlockCipher(new AesEngine());

        cipher.Init(encrypt, new ParametersWithIV(new KeyParameter(key), iv));
        int blockSize = cipher.GetBlockSize();
        if (input.Length % blockSize != 0)
        {
            throw new FormatException("Encrypted OpenSSH private key section is not block-aligned.");
        }

        byte[] output = new byte[input.Length];
        for (int offset = 0; offset < input.Length; offset += blockSize)
        {
            cipher.ProcessBlock(input, offset, output, offset);
        }

        return output;
    }

    private static byte[] DecryptAesGcm(byte[] key, byte[] iv, byte[] ciphertext, byte[] tag)
    {
        var gcm = new GcmBlockCipher(new AesEngine());
        gcm.Init(forEncryption: false, new AeadParameters(new KeyParameter(key), 128, iv));
        byte[] combined = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);

        byte[] output = new byte[gcm.GetOutputSize(combined.Length)];
        bool returnOutputDirectly = false;
        try
        {
            int len = gcm.ProcessBytes(combined, 0, combined.Length, output, 0);
            len += gcm.DoFinal(output, len);
            if (len == output.Length)
            {
                returnOutputDirectly = true;
                return output;
            }

            byte[] trimmed = new byte[len];
            Buffer.BlockCopy(output, 0, trimmed, 0, len);
            return trimmed;
        }
        catch (InvalidCipherTextException ex)
        {
            throw new CryptographicException("Invalid passphrase or corrupted OpenSSH private key.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
            if (!returnOutputDirectly)
            {
                CryptographicOperations.ZeroMemory(output);
            }
        }
    }
}
