using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OmniXterm.Contracts.Config;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

public sealed class LocalTrustProxyCommandStore : IProxyCommandTrustStore, IDisposable
{
    public const string DefaultFileName = "local-trust.json";
    private const long MaxTrustFileBytes = 4L * 1024 * 1024;
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 16,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _trustFilePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public LocalTrustProxyCommandStore(IAppDataPathResolver pathResolver)
    {
        ArgumentNullException.ThrowIfNull(pathResolver);
        _trustFilePath = pathResolver.GetConfigFilePath(DefaultFileName);
    }

    public LocalTrustProxyCommandStore(string trustFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustFilePath);
        _trustFilePath = Path.GetFullPath(trustFilePath);
    }

    public string TrustFilePath => _trustFilePath;

    public static string ComputeStaticCommandHash(string commandTemplate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandTemplate);
        string normalized = NormalizeCommand(commandTemplate);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash);
    }

    public string ComputeCommandHash(string commandTemplate) =>
        ComputeStaticCommandHash(commandTemplate);

    public async Task<bool> IsTrustedAsync(string commandTemplate, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(commandTemplate))
        {
            return false;
        }

        string normalized = NormalizeCommand(commandTemplate);
        string expectedHash = ComputeStaticCommandHash(normalized);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TrustDocument? doc = await ReadDocumentFailClosedAsync(ct).ConfigureAwait(false);
            if (doc is null)
            {
                return false;
            }

            foreach (TrustedProxyCommandEntry entry in doc.TrustedProxyCommands)
            {
                if (string.Equals(entry.Sha256Hash, expectedHash, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizeCommand(entry.CommandTemplate), normalized, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task TrustAsync(
        string commandTemplate,
        string? hostPattern = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandTemplate);

        string normalized = NormalizeCommand(commandTemplate);
        string hash = ComputeStaticCommandHash(normalized);
        var newEntry = new TrustedProxyCommandEntry(hash, normalized, DateTimeOffset.UtcNow, hostPattern);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TrustDocument doc = await ReadDocumentFailClosedAsync(ct).ConfigureAwait(false)
                ?? new TrustDocument(CurrentSchemaVersion, []);

            var updated = new List<TrustedProxyCommandEntry>(doc.TrustedProxyCommands.Count + 1);
            foreach (TrustedProxyCommandEntry existing in doc.TrustedProxyCommands)
            {
                if (!string.Equals(existing.Sha256Hash, hash, StringComparison.OrdinalIgnoreCase))
                {
                    updated.Add(existing);
                }
            }

            updated.Add(newEntry);
            await WriteDocumentAtomicallyAsync(new TrustDocument(CurrentSchemaVersion, updated), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RevokeAsync(string commandTemplate, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(commandTemplate))
        {
            return;
        }

        string hash = ComputeStaticCommandHash(commandTemplate);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TrustDocument? doc = await ReadDocumentFailClosedAsync(ct).ConfigureAwait(false);
            if (doc is null || doc.TrustedProxyCommands.Count == 0)
            {
                return;
            }

            List<TrustedProxyCommandEntry> remaining = doc.TrustedProxyCommands
                .Where(e => !string.Equals(e.Sha256Hash, hash, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (remaining.Count == doc.TrustedProxyCommands.Count)
            {
                return;
            }

            await WriteDocumentAtomicallyAsync(new TrustDocument(CurrentSchemaVersion, remaining), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TrustedProxyCommandEntry>> ListTrustedAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TrustDocument? doc = await ReadDocumentFailClosedAsync(ct).ConfigureAwait(false);
            return doc is null ? Array.Empty<TrustedProxyCommandEntry>() : doc.TrustedProxyCommands.ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private async Task<TrustDocument?> ReadDocumentFailClosedAsync(CancellationToken ct)
    {
        if (!File.Exists(_trustFilePath))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                _trustFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (stream.Length == 0 || stream.Length > MaxTrustFileBytes)
            {
                return null;
            }

            TrustDocument? doc = await JsonSerializer
                .DeserializeAsync<TrustDocument>(stream, SerializerOptions, ct)
                .ConfigureAwait(false);

            if (doc is null || doc.SchemaVersion != CurrentSchemaVersion || doc.TrustedProxyCommands is null)
            {
                return null;
            }

            List<TrustedProxyCommandEntry> sanitized = SanitizeEntries(doc.TrustedProxyCommands);
            return new TrustDocument(doc.SchemaVersion, sanitized);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<TrustedProxyCommandEntry> SanitizeEntries(List<TrustedProxyCommandEntry> entries)
    {
        var sanitized = new List<TrustedProxyCommandEntry>(entries.Count);
        foreach (TrustedProxyCommandEntry? entry in entries)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.Sha256Hash) ||
                string.IsNullOrWhiteSpace(entry.CommandTemplate))
            {
                continue;
            }

            sanitized.Add(entry);
        }

        return sanitized;
    }

    private async Task WriteDocumentAtomicallyAsync(TrustDocument document, CancellationToken ct)
    {
        string? directory = Path.GetDirectoryName(_trustFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{_trustFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, ct)
                    .ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (File.Exists(_trustFilePath))
            {
                File.Replace(tempPath, _trustFilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _trustFilePath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string NormalizeCommand(string commandTemplate) =>
        commandTemplate.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private sealed record TrustDocument(
        int SchemaVersion,
        List<TrustedProxyCommandEntry> TrustedProxyCommands);
}
