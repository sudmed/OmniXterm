using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

internal static class VaultCryptoOperations
{
    public static byte[] EncodePassword(ReadOnlySpan<char> password)
    {
        var byteCount = Encoding.UTF8.GetByteCount(password);
        var bytes = new byte[byteCount];
        Encoding.UTF8.GetBytes(password, bytes);
        return bytes;
    }

    public static void ValidateKdfOptions(VaultOptions options)
    {
        if (!Argon2Kdf.AreKdfParametersValid(
                options.Argon2MemoryKiB,
                options.Argon2Iterations,
                options.Argon2Parallelism))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid Argon2id KDF parameters.");
        }
    }

    public static Task<byte[]> DeriveKeyAsync(
        byte[] passwordBytes,
        byte[] salt,
        int memoryKiB,
        int iterations,
        int parallelism,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var key = new byte[VaultEnvelope.KeySize];
            Argon2Kdf.DeriveKey(passwordBytes, salt, memoryKiB, iterations, parallelism, key);
            return key;
        }, ct);
    }

    public static Task SaveVaultAsync(
        byte[] salt,
        byte[] key,
        VaultOptions options,
        IEnumerable<StoredVaultEntry> entries,
        bool rotateBackups,
        CancellationToken ct)
    {
        var snapshot = entries.ToArray();
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var buffer = new ZeroingByteBufferWriter();
            VaultPayloadSerializer.Serialize(snapshot, buffer);
            var envelope = VaultEnvelope.Encrypt(
                options.Argon2MemoryKiB,
                options.Argon2Iterations,
                options.Argon2Parallelism,
                salt,
                key,
                buffer.WrittenSpan);
            VaultFileBackupStorage.WriteAtomically(options.VaultFilePath, envelope, rotateBackups);
        }, ct);
    }

    public static Dictionary<string, StoredVaultEntry>? TryDecryptAndDeserialize(
        byte[] envelope,
        byte[] key)
    {
        byte[]? plaintext = null;
        try
        {
            plaintext = VaultEnvelope.DecryptAuthenticatedPayload(envelope, key);
            return VaultPayloadSerializer.Deserialize(plaintext);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }
}
