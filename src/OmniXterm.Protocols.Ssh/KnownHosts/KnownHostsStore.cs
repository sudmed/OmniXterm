using System.Security.Cryptography;
using System.Text;

namespace OmniXterm.Protocols.Ssh.KnownHosts;

public enum KnownHostStatus
{
    Unknown = 0,
    Matched = 1,
    Mismatch = 2,
    Revoked = 3,
}

public sealed record KnownHostCheckResult(
    KnownHostStatus Status,
    string ReceivedFingerprint,
    string? ExpectedFingerprint,
    string? ExpectedAlgorithm);

public sealed class KnownHostsStore
{
    private const long MaxKnownHostsBytes = 16L * 1024 * 1024;
    private static readonly SemaphoreSlim FileGate = new(1, 1);

    private readonly string _filePath;

    public KnownHostsStore(string? knownHostsPath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(knownHostsPath)
            ? GetDefaultKnownHostsPath()
            : Path.GetFullPath(knownHostsPath);
    }

    public string FilePath => _filePath;

    public static string GetDefaultKnownHostsPath()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".ssh", "known_hosts");
    }

    public static string ComputeSha256Fingerprint(ReadOnlySpan<byte> hostKeyBlob)
    {
        byte[] hash = SHA256.HashData(hostKeyBlob);
        string encoded = Convert.ToBase64String(hash).TrimEnd('=');
        return $"SHA256:{encoded}";
    }

    public async Task<KnownHostCheckResult> VerifyAsync(
        string host,
        int port,
        string algorithm,
        ReadOnlyMemory<byte> hostKeyBlob,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);

        string receivedFingerprint = ComputeSha256Fingerprint(hostKeyBlob.Span);
        IReadOnlyList<KnownHostEntry> entries = await ReadEntriesAsync(ct).ConfigureAwait(false);
        return EvaluateEntries(entries, host, port, algorithm, hostKeyBlob.Span, receivedFingerprint);
    }

    public async Task SaveHostKeyAsync(
        string host,
        int port,
        string algorithm,
        ReadOnlyMemory<byte> hostKeyBlob,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithm);

        string canonicalHost = KnownHostsHostMatcher.FormatCanonicalHost(host, port);
        string base64Key = Convert.ToBase64String(hostKeyBlob.Span);
        string newLine = $"{canonicalHost} {algorithm} {base64Key}";

        await FileGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            List<string> lines = File.Exists(_filePath)
                ? (await File.ReadAllLinesAsync(_filePath, Encoding.UTF8, ct).ConfigureAwait(false)).ToList()
                : [];

            if (!lines.Any(l => string.Equals(l.Trim(), newLine, StringComparison.Ordinal)))
            {
                lines.Add(newLine);
            }

            await WriteLinesAtomicallyAsync(lines, ct).ConfigureAwait(false);
        }
        finally
        {
            FileGate.Release();
        }
    }

    private static KnownHostCheckResult EvaluateEntries(
        IReadOnlyList<KnownHostEntry> entries,
        string host,
        int port,
        string algorithm,
        ReadOnlySpan<byte> hostKeyBlob,
        string receivedFingerprint)
    {
        string normalizedAlg = NormalizeAlgorithm(algorithm);
        KnownHostEntry? matchedEntry = null;
        KnownHostEntry? sameAlgorithmMismatch = null;
        KnownHostEntry? otherAlgorithmMismatch = null;

        foreach (KnownHostEntry entry in entries)
        {
            if (entry.IsCertAuthority || !KnownHostsHostMatcher.MatchesPatternList(entry.HostPatterns, host, port))
            {
                continue;
            }

            if (TryClassifyEntry(entry, hostKeyBlob, normalizedAlg, ref matchedEntry, ref sameAlgorithmMismatch, ref otherAlgorithmMismatch))
            {
                return new KnownHostCheckResult(KnownHostStatus.Revoked, receivedFingerprint, "REVOKED", entry.Algorithm);
            }
        }

        return BuildCheckResult(receivedFingerprint, matchedEntry, sameAlgorithmMismatch ?? otherAlgorithmMismatch);
    }

    private static bool TryClassifyEntry(
        KnownHostEntry entry,
        ReadOnlySpan<byte> hostKeyBlob,
        string normalizedAlg,
        ref KnownHostEntry? matchedEntry,
        ref KnownHostEntry? sameAlgorithmMismatch,
        ref KnownHostEntry? otherAlgorithmMismatch)
    {
        bool keyMatches = CryptographicOperations.FixedTimeEquals(entry.KeyBlob, hostKeyBlob);
        if (entry.IsRevoked)
        {
            return keyMatches;
        }

        bool algMatches = string.Equals(NormalizeAlgorithm(entry.Algorithm), normalizedAlg, StringComparison.Ordinal);
        if (keyMatches && algMatches)
        {
            matchedEntry ??= entry;
        }
        else if (algMatches)
        {
            sameAlgorithmMismatch ??= entry;
        }
        else
        {
            otherAlgorithmMismatch ??= entry;
        }

        return false;
    }

    private static KnownHostCheckResult BuildCheckResult(
        string receivedFingerprint,
        KnownHostEntry? matchedEntry,
        KnownHostEntry? mismatch)
    {
        if (matchedEntry is not null)
        {
            return new KnownHostCheckResult(KnownHostStatus.Matched, receivedFingerprint, receivedFingerprint, matchedEntry.Algorithm);
        }

        if (mismatch is not null)
        {
            return new KnownHostCheckResult(KnownHostStatus.Mismatch, receivedFingerprint, ComputeSha256Fingerprint(mismatch.KeyBlob), mismatch.Algorithm);
        }

        return new KnownHostCheckResult(KnownHostStatus.Unknown, receivedFingerprint, null, null);
    }

    private static string NormalizeAlgorithm(string algorithm) => algorithm switch
    {
        "rsa-sha2-512" or "rsa-sha2-256" => "ssh-rsa",
        _ => algorithm,
    };

    private async Task<IReadOnlyList<KnownHostEntry>> ReadEntriesAsync(CancellationToken ct)
    {
        await FileGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return Array.Empty<KnownHostEntry>();
            }

            var fileInfo = new FileInfo(_filePath);
            if (fileInfo.Length > MaxKnownHostsBytes)
            {
                throw new InvalidDataException(
                    $"known_hosts file '{_filePath}' exceeds maximum allowed size of {MaxKnownHostsBytes} bytes.");
            }

            if (fileInfo.Length == 0)
            {
                return Array.Empty<KnownHostEntry>();
            }

            string[] lines = await File.ReadAllLinesAsync(_filePath, Encoding.UTF8, ct).ConfigureAwait(false);
            var entries = new List<KnownHostEntry>(lines.Length);
            foreach (string line in lines)
            {
                if (TryParseLine(line, out KnownHostEntry? entry) && entry is not null)
                {
                    entries.Add(entry);
                }
            }

            return entries;
        }
        finally
        {
            FileGate.Release();
        }
    }

    private static bool TryParseLine(string rawLine, out KnownHostEntry? entry)
    {
        entry = null;
        string trimmed = rawLine.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
        {
            return false;
        }

        string[] parts = trimmed.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        int index = 0;
        bool isRevoked = false;
        bool isCertAuthority = false;

        if (parts.Length >= 4 && parts[0].StartsWith('@'))
        {
            isRevoked = string.Equals(parts[0], "@revoked", StringComparison.OrdinalIgnoreCase);
            isCertAuthority = string.Equals(parts[0], "@cert-authority", StringComparison.OrdinalIgnoreCase);
            index = 1;
        }

        if (parts.Length < index + 3)
        {
            return false;
        }

        try
        {
            byte[] keyBlob = Convert.FromBase64String(parts[index + 2]);
            if (keyBlob.Length == 0)
            {
                return false;
            }

            entry = new KnownHostEntry(parts[index], parts[index + 1], keyBlob, isRevoked, isCertAuthority);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private async Task WriteLinesAtomicallyAsync(IReadOnlyList<string> lines, CancellationToken ct)
    {
        string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string content = string.Join('\n', lines) + "\n";
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
                .ConfigureAwait(false);

            if (File.Exists(_filePath))
            {
                File.Replace(tempPath, _filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _filePath);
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

    private sealed record KnownHostEntry(
        string HostPatterns,
        string Algorithm,
        byte[] KeyBlob,
        bool IsRevoked,
        bool IsCertAuthority);
}
