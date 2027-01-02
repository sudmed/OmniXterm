using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using ECPoint = Org.BouncyCastle.Math.EC.ECPoint;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class SshPublicKeyCodec
{
    public const string AlgEd25519 = "ssh-ed25519";
    public const string AlgEcdsaP256 = "ecdsa-sha2-nistp256";
    public const string AlgEcdsaP384 = "ecdsa-sha2-nistp384";
    public const string AlgEcdsaP521 = "ecdsa-sha2-nistp521";
    public const string AlgRsa = "ssh-rsa";

    public static byte[] EncodePublicKeyBlob(AsymmetricKeyParameter publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);

        using var writer = new SshWireWriter();
        switch (publicKey)
        {
            case Ed25519PublicKeyParameters ed:
                writer.WriteUtf8String(AlgEd25519);
                writer.WriteString(ed.GetEncoded());
                return writer.ToArray();

            case ECPublicKeyParameters ec:
                (string algName, string curveName) = GetEcdsaAlgorithmAndCurve(ec.Parameters);
                writer.WriteUtf8String(algName);
                writer.WriteUtf8String(curveName);
                writer.WriteString(ec.Q.GetEncoded(compressed: false));
                return writer.ToArray();

            case RsaKeyParameters rsa when !rsa.IsPrivate:
                writer.WriteUtf8String(AlgRsa);
                writer.WriteMpint(rsa.Exponent);
                writer.WriteMpint(rsa.Modulus);
                return writer.ToArray();

            default:
                throw new NotSupportedException($"Unsupported SSH public key type '{publicKey.GetType().Name}'.");
        }
    }

    public static (AsymmetricKeyParameter PublicKey, string Algorithm, int KeyBits) ParsePublicKeyBlob(
        ReadOnlySpan<byte> blob)
    {
        var reader = new SshWireReader(blob);
        string algorithm = reader.ReadUtf8String();

        switch (algorithm)
        {
            case AlgEd25519:
                {
                    byte[] raw = reader.ReadStringBytes();
                    if (raw.Length != 32)
                    {
                        throw new FormatException("Invalid Ed25519 public key length.");
                    }

                    return (new Ed25519PublicKeyParameters(raw, 0), AlgEd25519, 256);
                }

            case AlgEcdsaP256:
            case AlgEcdsaP384:
            case AlgEcdsaP521:
                {
                    string curveName = reader.ReadUtf8String();
                    byte[] pointBytes = reader.ReadStringBytes();
                    (ECDomainParameters domain, int bits) = ResolveEcdsaDomain(algorithm, curveName);
                    ECPoint point = domain.Curve.DecodePoint(pointBytes);
                    return (new ECPublicKeyParameters(point, domain), algorithm, bits);
                }

            case AlgRsa:
                {
                    BigInteger e = reader.ReadMpint();
                    BigInteger n = reader.ReadMpint();
                    return (new RsaKeyParameters(isPrivate: false, n, e), AlgRsa, n.BitLength);
                }

            default:
                throw new NotSupportedException($"Unsupported SSH public key algorithm '{algorithm}'.");
        }
    }

    public static string ReadAlgorithmFromBlob(ReadOnlySpan<byte> blob)
    {
        var reader = new SshWireReader(blob);
        return reader.ReadUtf8String();
    }

    public static string FormatAuthorizedKeyLine(string algorithm, ReadOnlySpan<byte> publicKeyBlob, string? comment)
    {
        string b64 = Convert.ToBase64String(publicKeyBlob);
        return string.IsNullOrWhiteSpace(comment)
            ? $"{algorithm} {b64}"
            : $"{algorithm} {b64} {comment.Trim()}";
    }

    public static string ComputeSha256Fingerprint(ReadOnlySpan<byte> publicKeyBytes)
    {
        if (publicKeyBytes.IsEmpty)
        {
            throw new ArgumentException("Public key bytes cannot be empty.", nameof(publicKeyBytes));
        }

        byte[] rawBlob = ExtractRawPublicKeyBlob(publicKeyBytes);
        byte[] hash = SHA256.HashData(rawBlob);
        string b64 = Convert.ToBase64String(hash).TrimEnd('=');
        return $"SHA256:{b64}";
    }

    public static AsymmetricKeyParameter DerivePublicKey(AsymmetricKeyParameter privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);

        return privateKey switch
        {
            Ed25519PrivateKeyParameters ed => ed.GeneratePublicKey(),
            ECPrivateKeyParameters ec => new ECPublicKeyParameters(ec.Parameters.G.Multiply(ec.D).Normalize(), ec.Parameters),
            RsaPrivateCrtKeyParameters rsa => new RsaKeyParameters(isPrivate: false, rsa.Modulus, rsa.PublicExponent),
            _ => throw new NotSupportedException($"Cannot derive public key from '{privateKey.GetType().Name}'."),
        };
    }

    public static (string Algorithm, int KeyBits) GetAlgorithmAndBits(AsymmetricKeyParameter key)
    {
        return key switch
        {
            Ed25519PrivateKeyParameters or Ed25519PublicKeyParameters => (AlgEd25519, 256),
            ECKeyParameters ec => (GetEcdsaAlgorithmAndCurve(ec.Parameters).Algorithm, ec.Parameters.Curve.FieldSize),
            RsaKeyParameters rsa => (AlgRsa, rsa.Modulus.BitLength),
            _ => throw new NotSupportedException($"Unsupported SSH key type '{key.GetType().Name}'."),
        };
    }

    public static (string Algorithm, string CurveName) GetEcdsaAlgorithmAndCurve(ECDomainParameters domain)
    {
        return domain.Curve.FieldSize switch
        {
            256 => (AlgEcdsaP256, "nistp256"),
            384 => (AlgEcdsaP384, "nistp384"),
            521 => (AlgEcdsaP521, "nistp521"),
            _ => throw new NotSupportedException($"Unsupported ECDSA curve size {domain.Curve.FieldSize}."),
        };
    }

    public static (ECDomainParameters Domain, int Bits) ResolveEcdsaDomain(string algorithm, string curveName)
    {
        (string nistName, int bits) = (algorithm, curveName) switch
        {
            (AlgEcdsaP256, "nistp256") => ("secp256r1", 256),
            (AlgEcdsaP384, "nistp384") => ("secp384r1", 384),
            (AlgEcdsaP521, "nistp521") => ("secp521r1", 521),
            _ => throw new FormatException($"Mismatched ECDSA algorithm '{algorithm}' and curve '{curveName}'."),
        };

        X9ECParameters ecParams = SecNamedCurves.GetByName(nistName)
            ?? throw new InvalidOperationException($"Named curve '{nistName}' not found.");
        var domain = new ECDomainParameters(ecParams.Curve, ecParams.G, ecParams.N, ecParams.H, ecParams.GetSeed());
        return (domain, bits);
    }

    public static SshPublicKeyInfo BuildPublicKeyInfo(AsymmetricKeyParameter publicKey, string? comment)
    {
        byte[] blob = EncodePublicKeyBlob(publicKey);
        (string algorithm, int bits) = GetAlgorithmAndBits(publicKey);
        string line = FormatAuthorizedKeyLine(algorithm, blob, comment);
        string fingerprint = ComputeSha256Fingerprint(blob);
        return new SshPublicKeyInfo(algorithm, bits, blob, line, fingerprint, comment);
    }

    private static byte[] ExtractRawPublicKeyBlob(ReadOnlySpan<byte> input)
    {
        ReadOnlySpan<byte> trimmed = TrimAsciiWhitespace(input);
        if (LooksLikeAuthorizedKeyText(trimmed))
        {
            string line = Encoding.UTF8.GetString(trimmed);
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                throw new FormatException("Authorized key line must contain algorithm and Base64 key blob.");
            }

            return Convert.FromBase64String(parts[1]);
        }

        return input.ToArray();
    }

    private static bool LooksLikeAuthorizedKeyText(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("ssh-"u8)
            || data.StartsWith("ecdsa-sha2-"u8)
            || data.StartsWith("sk-ssh-"u8)
            || data.StartsWith("sk-ecdsa-"u8);
    }

    private static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> data)
    {
        int start = 0;
        int end = data.Length - 1;
        while (start <= end && IsAsciiWhitespace(data[start]))
        {
            start++;
        }

        while (end >= start && IsAsciiWhitespace(data[end]))
        {
            end--;
        }

        return start > end ? ReadOnlySpan<byte>.Empty : data.Slice(start, end - start + 1);
    }

    private static bool IsAsciiWhitespace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
