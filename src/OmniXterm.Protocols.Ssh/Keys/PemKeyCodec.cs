using System.Security.Cryptography;
using Org.BouncyCastle.Asn1.Nist;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities.IO.Pem;

namespace OmniXterm.Protocols.Ssh.Keys;

internal static class PemKeyCodec
{
    private const int Pkcs8Pbkdf2Iterations = 100_000;

    public static bool IsPemPrivateKey(string text) =>
        text.Contains("-----BEGIN ", StringComparison.Ordinal)
        && text.Contains("PRIVATE KEY-----", StringComparison.Ordinal)
        && !OpenSshKeyCodec.IsOpenSshPrivateKey(text);

    public static string EncodePkcs8Pem(AsymmetricKeyParameter privateKey, string? passphrase)
    {
        ArgumentNullException.ThrowIfNull(privateKey);

        PrivateKeyInfo keyInfo = PrivateKeyInfoFactory.CreatePrivateKeyInfo(privateKey);
        if (string.IsNullOrEmpty(passphrase))
        {
            byte[] der = keyInfo.GetEncoded();
            try
            {
                return WritePemObject("PRIVATE KEY", der);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(der);
            }
        }

        char[] passChars = passphrase.ToCharArray();
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        try
        {
            EncryptedPrivateKeyInfo encrypted = EncryptedPrivateKeyInfoFactory.CreateEncryptedPrivateKeyInfo(
                NistObjectIdentifiers.IdAes256Cbc,
                PkcsObjectIdentifiers.IdHmacWithSha256,
                passChars,
                salt,
                Pkcs8Pbkdf2Iterations,
                new SecureRandom(),
                keyInfo);

            byte[] der = encrypted.GetEncoded();
            try
            {
                return WritePemObject("ENCRYPTED PRIVATE KEY", der);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(der);
            }
        }
        finally
        {
            Array.Clear(passChars);
            CryptographicOperations.ZeroMemory(salt);
        }
    }

    public static string EncodeTraditionalPem(AsymmetricKeyParameter privateKey, string? passphrase)
    {
        ArgumentNullException.ThrowIfNull(privateKey);

        if (privateKey is Ed25519PrivateKeyParameters)
        {
            throw new NotSupportedException(
                "Traditional SEC1/PKCS#1 PEM format is not defined for Ed25519 keys. Use PKCS#8 PEM or OpenSSH format.");
        }

        using var writer = new StringWriter();
        var pemWriter = new Org.BouncyCastle.OpenSsl.PemWriter(writer);

        if (string.IsNullOrEmpty(passphrase))
        {
            pemWriter.WriteObject(privateKey);
        }
        else
        {
            char[] passChars = passphrase.ToCharArray();
            try
            {
                pemWriter.WriteObject(privateKey, "AES-256-CBC", passChars, new SecureRandom());
            }
            finally
            {
                Array.Clear(passChars);
            }
        }

        writer.Flush();
        return writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    public static ParsedSshPrivateKey Parse(string pemText, string? passphrase)
    {
        SshKeyLimits.ValidatePrivateKeySize(System.Text.Encoding.UTF8.GetByteCount(pemText));
        using var passwordFinder = new ClearingPasswordFinder(passphrase);
        using var reader = new StringReader(pemText);
        var pemReader = new Org.BouncyCastle.OpenSsl.PemReader(reader, passwordFinder);

        object? parsed;
        try
        {
            parsed = pemReader.ReadObject();
        }
        catch (Org.BouncyCastle.OpenSsl.PasswordException ex)
        {
            throw new CryptographicException("Private key is encrypted and requires a valid passphrase.", ex);
        }
        catch (Exception ex) when (ex is not CryptographicException and not NotSupportedException)
        {
            throw new CryptographicException("Failed to parse or decrypt PEM private key.", ex);
        }

        AsymmetricKeyParameter privateKey = parsed switch
        {
            AsymmetricCipherKeyPair pair => pair.Private,
            AsymmetricKeyParameter key when key.IsPrivate => key,
            _ => throw new FormatException("PEM content does not contain a supported private key."),
        };

        AsymmetricKeyParameter publicKey = SshPublicKeyCodec.DerivePublicKey(privateKey);
        (string algorithm, _) = SshPublicKeyCodec.GetAlgorithmAndBits(privateKey);
        return new ParsedSshPrivateKey(privateKey, publicKey, algorithm, Comment: null);
    }

    private static string WritePemObject(string type, byte[] content)
    {
        using var writer = new StringWriter();
        var pemWriter = new Org.BouncyCastle.Utilities.IO.Pem.PemWriter(writer);
        pemWriter.WriteObject(new PemObject(type, content));
        writer.Flush();
        return writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private sealed class ClearingPasswordFinder : IPasswordFinder, IDisposable
    {
        private readonly char[]? _password;

        public ClearingPasswordFinder(string? password)
        {
            _password = string.IsNullOrEmpty(password) ? null : password.ToCharArray();
        }

        public char[] GetPassword()
        {
            if (_password is null)
            {
                throw new Org.BouncyCastle.OpenSsl.PasswordException("Passphrase is required to decrypt private key.");
            }

            return (char[])_password.Clone();
        }

        public void Dispose()
        {
            if (_password is not null)
            {
                Array.Clear(_password);
            }
        }
    }
}
