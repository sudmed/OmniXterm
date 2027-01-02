using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class SshKeySigner
{
    public const uint FlagRsaSha256 = 0x02;
    public const uint FlagRsaSha512 = 0x04;

    public static byte[] SignToSshWireBlob(AsymmetricKeyParameter privateKey, ReadOnlySpan<byte> data, uint flags)
    {
        ArgumentNullException.ThrowIfNull(privateKey);

        return privateKey switch
        {
            Ed25519PrivateKeyParameters ed => SignEd25519(ed, data),
            ECPrivateKeyParameters ec => SignEcdsa(ec, data),
            RsaPrivateCrtKeyParameters rsa => SignRsa(rsa, data, flags),
            _ => throw new NotSupportedException($"Unsupported SSH signing key type '{privateKey.GetType().Name}'."),
        };
    }

    private static byte[] SignEd25519(Ed25519PrivateKeyParameters key, ReadOnlySpan<byte> data)
    {
        var signer = new Ed25519Signer();
        signer.Init(forSigning: true, key);
        byte[] payload = data.ToArray();
        signer.BlockUpdate(payload, 0, payload.Length);
        byte[] rawSig = signer.GenerateSignature();

        using var writer = new SshWireWriter();
        writer.WriteUtf8String(SshPublicKeyCodec.AlgEd25519);
        writer.WriteString(rawSig);
        return writer.ToArray();
    }

    private static byte[] SignEcdsa(ECPrivateKeyParameters key, ReadOnlySpan<byte> data)
    {
        (string algorithm, _) = SshPublicKeyCodec.GetEcdsaAlgorithmAndCurve(key.Parameters);
        IDigest digest = algorithm switch
        {
            SshPublicKeyCodec.AlgEcdsaP256 => new Sha256Digest(),
            SshPublicKeyCodec.AlgEcdsaP384 => new Sha384Digest(),
            SshPublicKeyCodec.AlgEcdsaP521 => new Sha512Digest(),
            _ => throw new NotSupportedException($"Unsupported ECDSA signing algorithm '{algorithm}'."),
        };

        byte[] payload = data.ToArray();
        digest.BlockUpdate(payload, 0, payload.Length);
        byte[] hash = new byte[digest.GetDigestSize()];
        digest.DoFinal(hash, 0);

        var ecdsa = new ECDsaSigner(new HMacDsaKCalculator(digest));
        ecdsa.Init(forSigning: true, key);
        BigInteger[] rs = ecdsa.GenerateSignature(hash);

        using var innerWriter = new SshWireWriter();
        innerWriter.WriteMpint(rs[0]);
        innerWriter.WriteMpint(rs[1]);
        byte[] encodedRs = innerWriter.ToArray();

        using var outerWriter = new SshWireWriter();
        outerWriter.WriteUtf8String(algorithm);
        outerWriter.WriteString(encodedRs);
        return outerWriter.ToArray();
    }

    private static byte[] SignRsa(RsaPrivateCrtKeyParameters key, ReadOnlySpan<byte> data, uint flags)
    {
        (string sigAlg, IDigest digest) = (flags & (FlagRsaSha512 | FlagRsaSha256)) switch
        {
            var f when (f & FlagRsaSha512) != 0 => ("rsa-sha2-512", (IDigest)new Sha512Digest()),
            var f when (f & FlagRsaSha256) != 0 => ("rsa-sha2-256", (IDigest)new Sha256Digest()),
            _ => (SshPublicKeyCodec.AlgRsa, (IDigest)new Sha1Digest()),
        };

        var signer = new RsaDigestSigner(digest);
        signer.Init(forSigning: true, key);
        byte[] payload = data.ToArray();
        signer.BlockUpdate(payload, 0, payload.Length);
        byte[] rawSig = signer.GenerateSignature();

        using var writer = new SshWireWriter();
        writer.WriteUtf8String(sigAlg);
        writer.WriteString(rawSig);
        return writer.ToArray();
    }
}
