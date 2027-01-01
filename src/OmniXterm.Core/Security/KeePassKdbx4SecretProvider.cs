using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

public sealed class KeePassKdbx4SecretProvider : IKeePassSecretProvider
{
    private const long MaxDatabaseFileBytes = 64L * 1024 * 1024;
    private readonly KeePassProviderOptions _options;
    private readonly Kdbx4Limits _limits;
    private readonly Lock _gate = new();
    private List<KeePassEntryRecord> _entries = [];
    private bool _isUnlocked;
    private bool _disposed;

    public KeePassKdbx4SecretProvider(KeePassProviderOptions options, Kdbx4Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DatabasePath);
        _options = options;
        _limits = (limits ?? Kdbx4Limits.Default).Validate();
    }

    public string Scheme => CredentialSchemes.KeePass;

    public string DatabasePath => _options.DatabasePath;

    public bool IsUnlocked
    {
        get
        {
            lock (_gate)
            {
                return _isUnlocked && !_disposed;
            }
        }
    }

    public Task<bool> UnlockAsync(
        ReadOnlyMemory<char> masterPassword,
        string? keyFilePath = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();

        if (_options.UseWindowsUserAccount)
        {
            throw Kdbx4DpapiDetector.CreateWindowsUserAccountException();
        }

        var effectiveKeyFile = string.IsNullOrWhiteSpace(keyFilePath) ? _options.KeyFilePath : keyFilePath;
        return Task.Run(() => UnlockCore(masterPassword, effectiveKeyFile, ct), ct);
    }

    private bool UnlockCore(
        ReadOnlyMemory<char> masterPassword,
        string? effectiveKeyFile,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fileBytes = ReadDatabaseBytes(_options.DatabasePath);

        Span<byte> masterCipherKey = stackalloc byte[32];
        Span<byte> hmacKey64 = stackalloc byte[64];
        List<KeePassEntryRecord>? parsedEntries = null;

        try
        {
            var header = Kdbx4Header.ParseAndVerifySha256(fileBytes);
            if (!Kdbx4KeyDerivator.TryDeriveAndVerifyKeys(
                    header, fileBytes, masterPassword.Span, effectiveKeyFile, masterCipherKey, hmacKey64, _limits, ct))
            {
                Lock();
                return false;
            }

            ct.ThrowIfCancellationRequested();
            parsedEntries = DecryptAndParseEntries(header, fileBytes, masterCipherKey, hmacKey64, _limits);
            CommitUnlockedEntries(ref parsedEntries);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileBytes);
            CryptographicOperations.ZeroMemory(masterCipherKey);
            CryptographicOperations.ZeroMemory(hmacKey64);
            if (parsedEntries is not null)
            {
                DisposeEntries(parsedEntries);
            }
        }
    }

    private static byte[] ReadDatabaseBytes(string databasePath)
    {
        var fileInfo = new FileInfo(databasePath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("KeePass database file not found.", databasePath);
        }

        if (fileInfo.Length > MaxDatabaseFileBytes)
        {
            throw new InvalidDataException("KeePass database file exceeds maximum allowed size.");
        }

        return File.ReadAllBytes(databasePath);
    }

    private static List<KeePassEntryRecord> DecryptAndParseEntries(
        Kdbx4Header header,
        byte[] fileBytes,
        ReadOnlySpan<byte> masterCipherKey,
        ReadOnlySpan<byte> hmacKey64,
        Kdbx4Limits limits)
    {
        byte[]? innerStreamKey = null;
        try
        {
            using var decrypted = Kdbx4StreamReader.DecryptAndDecompress(
                header, fileBytes.AsSpan(header.PayloadOffset), masterCipherKey, hmacKey64, limits);

            var xmlOffset = Kdbx4StreamReader.ParseInnerHeader(
                decrypted.WrittenSpan, out var innerStreamKind, out innerStreamKey);

            return Kdbx4XmlParser.ParseEntries(decrypted.WrittenSpan[xmlOffset..], innerStreamKind, innerStreamKey, limits);
        }
        finally
        {
            if (innerStreamKey is not null)
            {
                CryptographicOperations.ZeroMemory(innerStreamKey);
            }
        }
    }

    private void CommitUnlockedEntries(ref List<KeePassEntryRecord>? parsedEntries)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ClearEntriesLocked();
            _entries = parsedEntries!;
            parsedEntries = null;
            _isUnlocked = true;
        }
    }

    private static void DisposeEntries(List<KeePassEntryRecord> entries)
    {
        foreach (var entry in entries)
        {
            entry.Dispose();
        }

        entries.Clear();
    }

    public Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ThrowIfDisposed();

        var normalized = NormalizeLookupKey(key);
        lock (_gate)
        {
            if (!_isUnlocked)
            {
                throw new InvalidOperationException("KeePass database is locked.");
            }

            var match = FindEntryLocked(normalized);
            if (match is null)
            {
                return Task.FromResult<SecretEntry?>(null);
            }

            var secretCopy = match.PasswordBytes.ToArray();
            return Task.FromResult<SecretEntry?>(new SecretEntry(
                string.IsNullOrEmpty(match.UuidHex) ? match.FullPath : match.UuidHex,
                match.Title,
                SecretKind.Password,
                match.Username,
                secretCopy));
        }
    }

    public Task<IReadOnlyList<SecretMetadata>> ListEntriesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfDisposed();

        lock (_gate)
        {
            if (!_isUnlocked)
            {
                throw new InvalidOperationException("KeePass database is locked.");
            }

            var list = new List<SecretMetadata>(_entries.Count);
            foreach (var entry in _entries)
            {
                string id = string.IsNullOrEmpty(entry.UuidHex) ? entry.FullPath : entry.UuidHex;
                string name = string.IsNullOrWhiteSpace(entry.FullPath) ? entry.Title : entry.FullPath;
                list.Add(new SecretMetadata(
                    id,
                    string.IsNullOrWhiteSpace(name) ? id : name,
                    SecretKind.Password,
                    entry.Username,
                    DateTimeOffset.UtcNow));
            }

            return Task.FromResult<IReadOnlyList<SecretMetadata>>(list);
        }
    }

    public void Lock()
    {
        lock (_gate)
        {
            ClearEntriesLocked();
            _isUnlocked = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ClearEntriesLocked();
            _isUnlocked = false;
            _disposed = true;
        }
    }

    private static string NormalizeLookupKey(string rawKey)
    {
        var key = rawKey.Trim();
        if (key.StartsWith("//", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        return key.Trim('/');
    }

    private KeePassEntryRecord? FindEntryLocked(string key)
    {
        if (key.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase))
        {
            var targetUuid = NormalizeUuidHex(key[5..]);
            return _entries.FirstOrDefault(e =>
                string.Equals(e.UuidHex, targetUuid, StringComparison.OrdinalIgnoreCase));
        }

        var normalizedUuid = NormalizeUuidHex(key);
        if (normalizedUuid.Length == 32)
        {
            var byUuid = _entries.FirstOrDefault(e =>
                string.Equals(e.UuidHex, normalizedUuid, StringComparison.OrdinalIgnoreCase));
            if (byUuid is not null)
            {
                return byUuid;
            }
        }

        var byFullPath = _entries.FirstOrDefault(e =>
            string.Equals(e.FullPath, key, StringComparison.OrdinalIgnoreCase));
        if (byFullPath is not null)
        {
            return byFullPath;
        }

        var slashIndex = _entries.FirstOrDefault(e =>
            e.FullPath.EndsWith("/" + key, StringComparison.OrdinalIgnoreCase));
        if (slashIndex is not null)
        {
            return slashIndex;
        }

        return key.Contains('/', StringComparison.Ordinal)
            ? null
            : _entries.FirstOrDefault(e => string.Equals(e.Title, key, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeUuidHex(string value)
    {
        Span<char> hex = stackalloc char[32];
        var len = 0;
        foreach (var c in value)
        {
            if (c == '-' || char.IsWhiteSpace(c))
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(c) || len >= 32)
            {
                return string.Empty;
            }

            hex[len++] = char.ToLowerInvariant(c);
        }

        return len == 32 ? new string(hex) : string.Empty;
    }

    private void ClearEntriesLocked() => DisposeEntries(_entries);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
