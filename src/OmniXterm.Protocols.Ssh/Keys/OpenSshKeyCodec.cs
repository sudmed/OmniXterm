using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;

namespace OmniXterm.Protocols.Ssh.Keys;

internal sealed record ParsedSshPrivateKey(
    AsymmetricKeyParameter PrivateKey,
    AsymmetricKeyParameter PublicKey,
    string Algorithm,
    string? Comment);

internal static class OpenSshKeyCodec
{
    private const int DefaultBcryptRounds = 16;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("openssh-key-v1\0");

    public static bool IsOpenSshPrivateKey(string text) =>
        text.Contains(OpenSshKeyCipher.BeginMarker, StringComparison.Ordinal);

    public static string Encode(ParsedSshPrivateKey key, string? passphrase)
    {
        ArgumentNullException.ThrowIfNull(key);

        bool encrypt = !string.IsNullOrEmpty(passphrase);
        byte[] privateSection = BuildUnencryptedPrivateSection(key, encrypt ? 16 : 8);
        byte[]? encryptedSection = null;
        try
        {
            byte[] kdfOptions = BuildKdfAndEncrypt(privateSection, passphrase, out encryptedSection);
            byte[] envelope = BuildEnvelope(
                encrypt ? "aes256-ctr" : "none",
                encrypt ? "bcrypt" : "none",
                kdfOptions,
                SshPublicKeyCodec.EncodePublicKeyBlob(key.PublicKey),
                encryptedSection);
            try
            {
                return OpenSshKeyCipher.FormatArmor(envelope);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(envelope);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateSection);
            if (encryptedSection is not null && !ReferenceEquals(encryptedSection, privateSection))
            {
                CryptographicOperations.ZeroMemory(encryptedSection);
            }
        }
    }

    public static ParsedSshPrivateKey Parse(string pemText, string? passphrase)
    {
        SshKeyLimits.ValidatePrivateKeySize(Encoding.UTF8.GetByteCount(pemText));
        byte[] envelope = OpenSshKeyCipher.DecodeArmor(pemText);
        try
        {
            return ParseEnvelope(envelope, passphrase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(envelope);
        }
    }

    private static byte[] BuildKdfAndEncrypt(byte[] privateSection, string? passphrase, out byte[] encryptedSection)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            encryptedSection = privateSection;
            return [];
        }

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        encryptedSection = OpenSshKeyCipher.EncryptSection(privateSection, passphrase, salt, DefaultBcryptRounds);
        return OpenSshKeyCipher.BuildBcryptKdfOptions(salt, DefaultBcryptRounds);
    }

    private static byte[] BuildEnvelope(
        string cipherName,
        string kdfName,
        byte[] kdfOptions,
        byte[] publicBlob,
        byte[] encryptedSection)
    {
        using var writer = new SshWireWriter();
        writer.WriteRaw(Magic);
        writer.WriteUtf8String(cipherName);
        writer.WriteUtf8String(kdfName);
        writer.WriteString(kdfOptions);
        writer.WriteUInt32(1);
        writer.WriteString(publicBlob);
        writer.WriteString(encryptedSection);
        return writer.ToArray();
    }

    private static ParsedSshPrivateKey ParseEnvelope(byte[] envelope, string? passphrase)
    {
        var reader = new SshWireReader(envelope);
        if (!reader.ReadRawSpan(Magic.Length).SequenceEqual(Magic))
        {
            throw new FormatException("Invalid OpenSSH private key magic header.");
        }

        string cipherName = reader.ReadUtf8String();
        string kdfName = reader.ReadUtf8String();
        byte[] kdfOptions = reader.ReadStringBytes();
        uint keyCount = reader.ReadUInt32();
        if (keyCount != 1)
        {
            throw new FormatException($"Expected 1 key in OpenSSH container, found {keyCount}.");
        }

        _ = reader.ReadStringSpan();
        byte[] encryptedSection = reader.ReadStringBytes();
        byte[]? gcmTag = cipherName is "aes256-gcm@openssh.com" or "aes128-gcm@openssh.com"
            ? reader.ReadRawSpan(16).ToArray()
            : null;

        byte[] decrypted = OpenSshKeyCipher.DecryptSection(
            cipherName, kdfName, kdfOptions, encryptedSection, gcmTag, passphrase);
        try
        {
            return ParseDecryptedPrivateSection(decrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decrypted);
            CryptographicOperations.ZeroMemory(encryptedSection);
        }
    }

    private static byte[] BuildUnencryptedPrivateSection(ParsedSshPrivateKey key, int blockSize)
    {
        Span<byte> checkBytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(checkBytes);
        uint checkInt = BinaryPrimitives.ReadUInt32BigEndian(checkBytes);

        using var writer = new SshWireWriter();
        writer.WriteUInt32(checkInt);
        writer.WriteUInt32(checkInt);
        WritePrivateKeyBody(writer, key);
        writer.WriteUtf8String(key.Comment ?? string.Empty);

        byte[] unpadded = writer.ToArray();
        int padLen = blockSize - (unpadded.Length % blockSize);
        if (padLen == blockSize)
        {
            padLen = 0;
        }

        byte[] padded = new byte[unpadded.Length + padLen];
        Buffer.BlockCopy(unpadded, 0, padded, 0, unpadded.Length);
        for (int i = 0; i < padLen; i++)
        {
            padded[unpadded.Length + i] = (byte)(i + 1);
        }

        CryptographicOperations.ZeroMemory(unpadded);
        return padded;
    }

    private static void WritePrivateKeyBody(SshWireWriter writer, ParsedSshPrivateKey key)
    {
        switch (key.PrivateKey)
        {
            case Ed25519PrivateKeyParameters ed:
                WriteEd25519Body(writer, ed);
                break;
            case ECPrivateKeyParameters ec:
                WriteEcdsaBody(writer, ec, (ECPublicKeyParameters)key.PublicKey);
                break;
            case RsaPrivateCrtKeyParameters rsa:
                WriteRsaBody(writer, rsa);
                break;
            default:
                throw new NotSupportedException($"Unsupported private key type '{key.PrivateKey.GetType().Name}'.");
        }
    }

    private static void WriteEd25519Body(SshWireWriter writer, Ed25519PrivateKeyParameters ed)
    {
        byte[] pub = ed.GeneratePublicKey().GetEncoded();
        byte[] priv = ed.GetEncoded();
        byte[] combined = new byte[64];
        try
        {
            Buffer.BlockCopy(priv, 0, combined, 0, 32);
            Buffer.BlockCopy(pub, 0, combined, 32, 32);
            writer.WriteUtf8String(SshPublicKeyCodec.AlgEd25519);
            writer.WriteString(pub);
            writer.WriteString(combined);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(priv);
            CryptographicOperations.ZeroMemory(combined);
        }
    }

    private static void WriteEcdsaBody(SshWireWriter writer, ECPrivateKeyParameters ec, ECPublicKeyParameters pub)
    {
        (string alg, string curve) = SshPublicKeyCodec.GetEcdsaAlgorithmAndCurve(ec.Parameters);
        writer.WriteUtf8String(alg);
        writer.WriteUtf8String(curve);
        writer.WriteString(pub.Q.GetEncoded(compressed: false));
        writer.WriteMpint(ec.D);
    }

    private static void WriteRsaBody(SshWireWriter writer, RsaPrivateCrtKeyParameters rsa)
    {
        writer.WriteUtf8String(SshPublicKeyCodec.AlgRsa);
        writer.WriteMpint(rsa.Modulus);
        writer.WriteMpint(rsa.PublicExponent);
        writer.WriteMpint(rsa.Exponent);
        writer.WriteMpint(rsa.QInv);
        writer.WriteMpint(rsa.P);
        writer.WriteMpint(rsa.Q);
    }

    private static ParsedSshPrivateKey ParseDecryptedPrivateSection(byte[] decrypted)
    {
        var reader = new SshWireReader(decrypted);
        if (reader.ReadUInt32() != reader.ReadUInt32())
        {
            throw new CryptographicException("Invalid passphrase or corrupted OpenSSH private key.");
        }

        string algorithm = reader.ReadUtf8String();
        AsymmetricKeyParameter privateKey = ReadPrivateKeyBody(ref reader, algorithm);
        string comment = reader.ReadUtf8String();

        for (int pad = 1; reader.Remaining > 0; pad++)
        {
            if (reader.ReadByte() != (byte)pad)
            {
                throw new CryptographicException("Invalid padding in OpenSSH private key (wrong passphrase).");
            }
        }

        AsymmetricKeyParameter publicKey = SshPublicKeyCodec.DerivePublicKey(privateKey);
        return new ParsedSshPrivateKey(privateKey, publicKey, algorithm, string.IsNullOrEmpty(comment) ? null : comment);
    }

    private static AsymmetricKeyParameter ReadPrivateKeyBody(ref SshWireReader reader, string algorithm) => algorithm switch
    {
        SshPublicKeyCodec.AlgEd25519 => ReadEd25519Body(ref reader),
        SshPublicKeyCodec.AlgEcdsaP256 or SshPublicKeyCodec.AlgEcdsaP384 or SshPublicKeyCodec.AlgEcdsaP521 =>
            ReadEcdsaBody(ref reader, algorithm),
        SshPublicKeyCodec.AlgRsa => ReadRsaBody(ref reader),
        _ => throw new NotSupportedException($"Unsupported OpenSSH key algorithm '{algorithm}'."),
    };

    private static Ed25519PrivateKeyParameters ReadEd25519Body(ref SshWireReader reader)
    {
        _ = reader.ReadStringSpan();
        byte[] priv64 = reader.ReadStringBytes();
        try
        {
            if (priv64.Length != 64)
            {
                throw new FormatException("Invalid Ed25519 private key length.");
            }

            return new Ed25519PrivateKeyParameters(priv64, 0);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(priv64);
        }
    }

    private static ECPrivateKeyParameters ReadEcdsaBody(ref SshWireReader reader, string algorithm)
    {
        string curveName = reader.ReadUtf8String();
        _ = reader.ReadStringSpan();
        BigInteger d = reader.ReadMpint();
        (ECDomainParameters domain, _) = SshPublicKeyCodec.ResolveEcdsaDomain(algorithm, curveName);
        return new ECPrivateKeyParameters(d, domain);
    }

    private static RsaPrivateCrtKeyParameters ReadRsaBody(ref SshWireReader reader)
    {
        BigInteger n = reader.ReadMpint();
        BigInteger e = reader.ReadMpint();
        BigInteger d = reader.ReadMpint();
        BigInteger iqmp = reader.ReadMpint();
        BigInteger p = reader.ReadMpint();
        BigInteger q = reader.ReadMpint();
        SshKeyLimits.ValidateRsaParameters(n, e, d, p, q);
        BigInteger dp = d.Remainder(p.Subtract(BigInteger.One));
        BigInteger dq = d.Remainder(q.Subtract(BigInteger.One));
        return new RsaPrivateCrtKeyParameters(n, e, d, p, q, dp, dq, iqmp);
    }
}
