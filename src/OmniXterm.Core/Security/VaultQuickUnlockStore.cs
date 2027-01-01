using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

internal sealed class VaultQuickUnlockStore
{
    private const byte FormatVersion = 1;
    private const int HeaderSize = 6;
    private static ReadOnlySpan<byte> Magic => "OXQ1"u8;
    private static ReadOnlySpan<byte> EntropyPrefix => "OmniXterm.Vault.QuickUnlock.v1:"u8;

    private readonly string _filePath;
    private readonly IDataProtector _dataProtector;

    public VaultQuickUnlockStore(VaultOptions options, IDataProtector dataProtector)
    {
        _filePath = string.IsNullOrWhiteSpace(options.QuickUnlockKeyFilePath)
            ? $"{options.VaultFilePath}.quick"
            : options.QuickUnlockKeyFilePath;
        _dataProtector = dataProtector;
    }

    public bool Exists => File.Exists(_filePath);

    public async Task SaveAsync(
        byte[] masterKey,
        byte[] vaultSalt,
        bool requireUserVerification,
        CancellationToken ct)
    {
        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            Span<byte> header = stackalloc byte[HeaderSize];
            BuildHeader(requireUserVerification, header);
            var entropy = BuildEntropy(header, vaultSalt);
            byte[]? wrapped = null;
            byte[]? payload = null;
            try
            {
                wrapped = _dataProtector.Protect(masterKey, entropy);
                payload = new byte[HeaderSize + wrapped.Length];
                header.CopyTo(payload);
                wrapped.CopyTo(payload.AsSpan(HeaderSize));
                WriteAtomically(_filePath, payload);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(entropy);
                if (wrapped is not null)
                {
                    CryptographicOperations.ZeroMemory(wrapped);
                }

                if (payload is not null)
                {
                    CryptographicOperations.ZeroMemory(payload);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    public bool TryReadBlob(out bool requireUserVerification, out byte[] header, out byte[] wrappedKey)
    {
        requireUserVerification = false;
        header = [];
        wrappedKey = [];
        if (!Exists)
        {
            return false;
        }

        var raw = File.ReadAllBytes(_filePath);
        if (raw.Length <= HeaderSize ||
            !raw.AsSpan(0, 4).SequenceEqual(Magic) ||
            raw[4] != FormatVersion ||
            raw[5] > 1)
        {
            return false;
        }

        requireUserVerification = raw[5] == 1;
        header = raw.AsSpan(0, HeaderSize).ToArray();
        wrappedKey = raw.AsSpan(HeaderSize).ToArray();
        return true;
    }

    public bool TryUnprotectKey(
        ReadOnlySpan<byte> quickUnlockHeader,
        ReadOnlySpan<byte> wrappedKey,
        ReadOnlySpan<byte> vaultSalt,
        out byte[] masterKey)
    {
        masterKey = [];
        if (quickUnlockHeader.Length != HeaderSize)
        {
            return false;
        }

        var entropy = BuildEntropy(quickUnlockHeader, vaultSalt);
        try
        {
            masterKey = _dataProtector.Unprotect(wrappedKey, entropy);
            if (masterKey.Length != VaultEnvelope.KeySize)
            {
                CryptographicOperations.ZeroMemory(masterKey);
                masterKey = [];
                return false;
            }

            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(entropy);
        }
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }, ct);
    }

    internal static void WriteAtomically(string targetPath, ReadOnlySpan<byte> data)
    {
        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }
    }

    private static void BuildHeader(bool requireUserVerification, Span<byte> header)
    {
        Magic.CopyTo(header);
        header[4] = FormatVersion;
        header[5] = requireUserVerification ? (byte)1 : (byte)0;
    }

    private static byte[] BuildEntropy(ReadOnlySpan<byte> quickUnlockHeader, ReadOnlySpan<byte> vaultSalt)
    {
        var entropy = new byte[EntropyPrefix.Length + quickUnlockHeader.Length + vaultSalt.Length];
        EntropyPrefix.CopyTo(entropy);
        quickUnlockHeader.CopyTo(entropy.AsSpan(EntropyPrefix.Length));
        vaultSalt.CopyTo(entropy.AsSpan(EntropyPrefix.Length + quickUnlockHeader.Length));
        return entropy;
    }
}
