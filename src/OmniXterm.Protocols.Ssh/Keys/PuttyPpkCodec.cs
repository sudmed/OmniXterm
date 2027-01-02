using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class PuttyPpkCodec
{
    public static bool IsPuttyPpk(string text) =>
        text.Contains(PuttyPpkDocumentSerializer.HeaderV3, StringComparison.Ordinal)
        || text.Contains(PuttyPpkDocumentSerializer.HeaderV2, StringComparison.Ordinal);

    public static string Encode(ParsedSshPrivateKey key, int version, string? passphrase)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (version is not (2 or 3))
        {
            throw new ArgumentOutOfRangeException(nameof(version), "PuTTY PPK version must be 2 or 3.");
        }

        bool encrypt = !string.IsNullOrEmpty(passphrase);
        byte[] publicBlob = SshPublicKeyCodec.EncodePublicKeyBlob(key.PublicKey);
        byte[] rawPrivate = EncodePrivateBlob(key.PrivateKey);
        byte[] paddedPrivate = encrypt ? PadToAesBlock(rawPrivate) : rawPrivate;
        try
        {
            return EncryptAndFormat(key, version, encrypt, passphrase, publicBlob, paddedPrivate);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawPrivate);
            if (!ReferenceEquals(paddedPrivate, rawPrivate))
            {
                CryptographicOperations.ZeroMemory(paddedPrivate);
            }
        }
    }

    public static ParsedSshPrivateKey Parse(string ppkText, string? passphrase)
    {
        PuttyPpkDocument doc = PuttyPpkDocumentSerializer.Parse(ppkText);
        bool encrypted = ValidateEncryptionMode(doc.Encryption, passphrase);
        try
        {
            byte[] decryptedPrivate = DecryptAndVerifyMac(doc, encrypted, passphrase);
            try
            {
                AsymmetricKeyParameter privateKey = DecodePrivateBlob(doc.Algorithm, doc.PublicBlob, decryptedPrivate);
                AsymmetricKeyParameter publicKey = SshPublicKeyCodec.DerivePublicKey(privateKey);
                return new ParsedSshPrivateKey(
                    privateKey, publicKey, doc.Algorithm, string.IsNullOrEmpty(doc.Comment) ? null : doc.Comment);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decryptedPrivate);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(doc.PrivateBlob);
        }
    }

    private static string EncryptAndFormat(
        ParsedSshPrivateKey key,
        int version,
        bool encrypt,
        string? passphrase,
        byte[] publicBlob,
        byte[] paddedPrivate)
    {
        string comment = key.Comment ?? string.Empty;
        string encryption = encrypt ? "aes256-cbc" : "none";
        byte[]? cipherKey = null;
        byte[]? iv = null;
        byte[]? macKey = null;
        byte[]? encryptedPrivate = null;
        byte[]? macData = null;

        try
        {
            PuttyPpkCrypto.ResolveEncryptionKeys(version, encrypt, passphrase, out PuttyArgon2Params? argon2, out cipherKey, out iv, out macKey);
            encryptedPrivate = encrypt
                ? PuttyPpkCrypto.ApplyAes256Cbc(encrypt: true, cipherKey!, iv!, paddedPrivate)
                : paddedPrivate;
            macData = PuttyPpkCrypto.BuildMacData(key.Algorithm, encryption, comment, publicBlob, paddedPrivate);
            byte[] mac = version == 3
                ? PuttyPpkCrypto.ComputeHmacSha256(macKey, macData)
                : PuttyPpkCrypto.ComputeHmacSha1(macKey, macData);

            return PuttyPpkDocumentSerializer.Format(
                version, key.Algorithm, encryption, comment, publicBlob, encryptedPrivate, argon2, mac);
        }
        finally
        {
            if (encryptedPrivate is not null && !ReferenceEquals(encryptedPrivate, paddedPrivate))
            {
                CryptographicOperations.ZeroMemory(encryptedPrivate);
            }

            ZeroIfNotNull(cipherKey);
            ZeroIfNotNull(iv);
            ZeroIfNotNull(macKey);
            ZeroIfNotNull(macData);
        }
    }

    private static bool ValidateEncryptionMode(string encryption, string? passphrase)
    {
        bool encrypted = !string.Equals(encryption, "none", StringComparison.Ordinal);
        if (encrypted && !string.Equals(encryption, "aes256-cbc", StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Unsupported PuTTY PPK encryption '{encryption}'.");
        }

        if (encrypted && string.IsNullOrEmpty(passphrase))
        {
            throw new CryptographicException("PuTTY PPK key is encrypted and requires a passphrase.");
        }

        return encrypted;
    }

    private static byte[] DecryptAndVerifyMac(PuttyPpkDocument doc, bool encrypted, string? passphrase)
    {
        byte[]? cipherKey = null;
        byte[]? iv = null;
        byte[]? macKey = null;
        byte[]? macData = null;
        byte[]? decryptedPrivate = null;
        try
        {
            PuttyPpkCrypto.ResolveDecryptionKeys(doc, encrypted, passphrase, out cipherKey, out iv, out macKey);
            decryptedPrivate = encrypted
                ? PuttyPpkCrypto.ApplyAes256Cbc(encrypt: false, cipherKey!, iv!, doc.PrivateBlob)
                : doc.PrivateBlob.ToArray();

            macData = PuttyPpkCrypto.BuildMacData(doc.Algorithm, doc.Encryption, doc.Comment, doc.PublicBlob, decryptedPrivate);
            byte[] computedMac = doc.Version == 3
                ? PuttyPpkCrypto.ComputeHmacSha256(macKey, macData)
                : PuttyPpkCrypto.ComputeHmacSha1(macKey, macData);

            if (!CryptographicOperations.FixedTimeEquals(computedMac, doc.PrivateMac))
            {
                CryptographicOperations.ZeroMemory(decryptedPrivate);
                throw new CryptographicException("PuTTY PPK Private-MAC verification failed (invalid passphrase or corrupted key).");
            }

            return decryptedPrivate;
        }
        finally
        {
            ZeroIfNotNull(cipherKey);
            ZeroIfNotNull(iv);
            ZeroIfNotNull(macKey);
            ZeroIfNotNull(macData);
        }
    }

    private static byte[] EncodePrivateBlob(AsymmetricKeyParameter privateKey)
    {
        using var writer = new SshWireWriter();
        switch (privateKey)
        {
            case Ed25519PrivateKeyParameters ed:
                byte[] seed = ed.GetEncoded();
                try
                {
                    writer.WriteString(seed);
                    return writer.ToArray();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(seed);
                }

            case ECPrivateKeyParameters ec:
                writer.WriteMpint(ec.D);
                return writer.ToArray();

            case RsaPrivateCrtKeyParameters rsa:
                writer.WriteMpint(rsa.Exponent);
                writer.WriteMpint(rsa.P);
                writer.WriteMpint(rsa.Q);
                writer.WriteMpint(rsa.QInv);
                return writer.ToArray();

            default:
                throw new NotSupportedException($"Unsupported key type for PuTTY PPK: '{privateKey.GetType().Name}'.");
        }
    }

    private static AsymmetricKeyParameter DecodePrivateBlob(string algorithm, byte[] publicBlob, byte[] privateBlob)
    {
        var privReader = new SshWireReader(privateBlob);
        return algorithm switch
        {
            SshPublicKeyCodec.AlgEd25519 => DecodeEd25519Seed(ref privReader),
            SshPublicKeyCodec.AlgEcdsaP256 or SshPublicKeyCodec.AlgEcdsaP384 or SshPublicKeyCodec.AlgEcdsaP521 =>
                DecodeEcdsaPrivate(ref privReader, publicBlob),
            SshPublicKeyCodec.AlgRsa => DecodeRsaPrivate(ref privReader, publicBlob),
            _ => throw new NotSupportedException($"Unsupported PuTTY PPK key algorithm '{algorithm}'."),
        };
    }

    private static Ed25519PrivateKeyParameters DecodeEd25519Seed(ref SshWireReader reader)
    {
        byte[] seed = reader.ReadStringBytes();
        try
        {
            if (seed.Length != 32)
            {
                throw new FormatException("Invalid Ed25519 private seed in PPK.");
            }

            return new Ed25519PrivateKeyParameters(seed, 0);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    private static ECPrivateKeyParameters DecodeEcdsaPrivate(ref SshWireReader reader, byte[] publicBlob)
    {
        (AsymmetricKeyParameter pubKey, _, _) = SshPublicKeyCodec.ParsePublicKeyBlob(publicBlob);
        var ecPub = (ECPublicKeyParameters)pubKey;
        return new ECPrivateKeyParameters(reader.ReadMpint(), ecPub.Parameters);
    }

    private static RsaPrivateCrtKeyParameters DecodeRsaPrivate(ref SshWireReader reader, byte[] publicBlob)
    {
        (AsymmetricKeyParameter pubKey, _, _) = SshPublicKeyCodec.ParsePublicKeyBlob(publicBlob);
        var rsaPub = (RsaKeyParameters)pubKey;
        BigInteger d = reader.ReadMpint();
        BigInteger p = reader.ReadMpint();
        BigInteger q = reader.ReadMpint();
        BigInteger iqmp = reader.ReadMpint();
        SshKeyLimits.ValidateRsaParameters(rsaPub.Modulus, rsaPub.Exponent, d, p, q);
        BigInteger dp = d.Remainder(p.Subtract(BigInteger.One));
        BigInteger dq = d.Remainder(q.Subtract(BigInteger.One));
        return new RsaPrivateCrtKeyParameters(rsaPub.Modulus, rsaPub.Exponent, d, p, q, dp, dq, iqmp);
    }

    private static byte[] PadToAesBlock(byte[] input)
    {
        int rem = input.Length % 16;
        if (rem == 0)
        {
            return input.ToArray();
        }

        int padLen = 16 - rem;
        byte[] padded = new byte[input.Length + padLen];
        Buffer.BlockCopy(input, 0, padded, 0, input.Length);
        RandomNumberGenerator.Fill(padded.AsSpan(input.Length, padLen));
        return padded;
    }

    private static void ZeroIfNotNull(byte[]? buffer)
    {
        if (buffer is { Length: > 0 })
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }
}
