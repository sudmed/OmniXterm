using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace OmniXterm.Protocols.Ssh.Keys;

public sealed class SshKeyService : ISshKeyService
{
    private static readonly BigInteger RsaPublicExponent = BigInteger.ValueOf(65537);

    public GeneratedKeyPair Generate(SshKeyAlgorithm algorithm, string? comment, string? passphrase)
    {
        AsymmetricCipherKeyPair pair = GenerateKeyPair(algorithm);
        (string sshAlg, _) = SshPublicKeyCodec.GetAlgorithmAndBits(pair.Public);
        var parsed = new ParsedSshPrivateKey(pair.Private, pair.Public, sshAlg, comment);

        string openSshPrivateText = OpenSshKeyCodec.Encode(parsed, passphrase);
        byte[] privateKeyBytes = Encoding.UTF8.GetBytes(openSshPrivateText);
        SshPublicKeyInfo pubInfo = SshPublicKeyCodec.BuildPublicKeyInfo(pair.Public, comment);

        return new GeneratedKeyPair(
            algorithm,
            privateKeyBytes,
            pubInfo.AuthorizedKeyLine,
            pubInfo.Sha256Fingerprint,
            comment);
    }

    public string ConvertPrivateKey(
        ReadOnlySpan<byte> inputKey,
        string? inputPassphrase,
        SshKeyFormat targetFormat,
        string? outputPassphrase)
    {
        ParsedSshPrivateKey parsed = ParsePrivateKey(inputKey, inputPassphrase);
        return targetFormat switch
        {
            SshKeyFormat.OpenSsh => OpenSshKeyCodec.Encode(parsed, outputPassphrase),
            SshKeyFormat.Pkcs8Pem => PemKeyCodec.EncodePkcs8Pem(parsed.PrivateKey, outputPassphrase),
            SshKeyFormat.Sec1Pem => PemKeyCodec.EncodeTraditionalPem(parsed.PrivateKey, outputPassphrase),
            SshKeyFormat.PuttyPpkV3 => PuttyPpkCodec.Encode(parsed, version: 3, outputPassphrase),
            SshKeyFormat.PuttyPpkV2 => PuttyPpkCodec.Encode(parsed, version: 2, outputPassphrase),
            _ => throw new ArgumentOutOfRangeException(nameof(targetFormat), targetFormat, "Unsupported target SSH key format."),
        };
    }

    public string ComputeSha256Fingerprint(ReadOnlySpan<byte> publicKeyBytes) =>
        SshPublicKeyCodec.ComputeSha256Fingerprint(publicKeyBytes);

    public SshPublicKeyInfo InspectPrivateKey(ReadOnlySpan<byte> inputKey, string? inputPassphrase)
    {
        ParsedSshPrivateKey parsed = ParsePrivateKey(inputKey, inputPassphrase);
        return SshPublicKeyCodec.BuildPublicKeyInfo(parsed.PublicKey, parsed.Comment);
    }

    internal static ParsedSshPrivateKey ParsePrivateKey(ReadOnlySpan<byte> inputKey, string? passphrase)
    {
        SshKeyLimits.ValidatePrivateKeySize(inputKey.Length);

        byte[] copy = inputKey.ToArray();
        try
        {
            string text = Encoding.UTF8.GetString(copy).Trim();
            if (OpenSshKeyCodec.IsOpenSshPrivateKey(text))
            {
                return OpenSshKeyCodec.Parse(text, passphrase);
            }

            if (PuttyPpkCodec.IsPuttyPpk(text))
            {
                return PuttyPpkCodec.Parse(text, passphrase);
            }

            if (PemKeyCodec.IsPemPrivateKey(text))
            {
                return PemKeyCodec.Parse(text, passphrase);
            }

            throw new FormatException("Unrecognized private key format. Supported formats: OpenSSH, PEM (PKCS#1/SEC1), PKCS#8, PuTTY PPK v2/v3.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    private static AsymmetricCipherKeyPair GenerateKeyPair(SshKeyAlgorithm algorithm)
    {
        var random = new SecureRandom();
        return algorithm switch
        {
            SshKeyAlgorithm.Ed25519 => GenerateEd25519(random),
            SshKeyAlgorithm.EcdsaP256 => GenerateEcdsa("secp256r1", random),
            SshKeyAlgorithm.EcdsaP384 => GenerateEcdsa("secp384r1", random),
            SshKeyAlgorithm.EcdsaP521 => GenerateEcdsa("secp521r1", random),
            SshKeyAlgorithm.Rsa2048 => GenerateRsa(2048, random),
            SshKeyAlgorithm.Rsa4096 => GenerateRsa(4096, random),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported SSH key algorithm."),
        };
    }

    private static AsymmetricCipherKeyPair GenerateEd25519(SecureRandom random)
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(random));
        return gen.GenerateKeyPair();
    }

    private static AsymmetricCipherKeyPair GenerateEcdsa(string curveName, SecureRandom random)
    {
        X9ECParameters ecParams = SecNamedCurves.GetByName(curveName)
            ?? throw new InvalidOperationException($"Named curve '{curveName}' not found.");
        var domain = new ECDomainParameters(ecParams.Curve, ecParams.G, ecParams.N, ecParams.H, ecParams.GetSeed());
        var gen = new ECKeyPairGenerator();
        gen.Init(new ECKeyGenerationParameters(domain, random));
        return gen.GenerateKeyPair();
    }

    private static AsymmetricCipherKeyPair GenerateRsa(int bits, SecureRandom random)
    {
        var gen = new RsaKeyPairGenerator();
        gen.Init(new RsaKeyGenerationParameters(RsaPublicExponent, random, bits, certainty: 80));
        return gen.GenerateKeyPair();
    }
}
