using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Ssh.Sftp;

public sealed partial class RemoteFileEditSyncService : IAsyncDisposable
{
    private const int MaxFileNameLength = 120;
    private const int MaxSharingRetries = 6;
    private const int WipeBufferSize = 16_384;

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly string _tempEditRootDirectory;
    private readonly IUserOnlyPathAclProtector? _aclProtector;
    private readonly TimeSpan _debounceInterval;
    private readonly TimeSpan _sharingRetryInterval;
    private readonly ConcurrentDictionary<string, ActiveEditEntry> _activeEdits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _sessionDirectories = new(StringComparer.Ordinal);
    private int _disposed;

    public RemoteFileEditSyncService(
        string tempEditRootDirectory,
        IUserOnlyPathAclProtector? aclProtector = null,
        TimeSpan? debounceInterval = null,
        TimeSpan? sharingRetryInterval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempEditRootDirectory);
        _tempEditRootDirectory = Path.GetFullPath(tempEditRootDirectory);
        _aclProtector = aclProtector;
        _debounceInterval = debounceInterval is { Ticks: > 0 } ? debounceInterval.Value : TimeSpan.FromMilliseconds(400);
        _sharingRetryInterval = sharingRetryInterval is { Ticks: > 0 } ? sharingRetryInterval.Value : TimeSpan.FromMilliseconds(80);
    }

    public string TempEditRootDirectory => _tempEditRootDirectory;

    public int ActiveEditCount => _activeEdits.Count;

    public event Action<RemoteEditSyncEvent>? SyncStateChanged;

    public int CleanupOrphanTempDirectories()
    {
        if (!Directory.Exists(_tempEditRootDirectory))
        {
            return 0;
        }

        int removed = 0;
        var activeDirs = new HashSet<string>(_sessionDirectories.Values, StringComparer.OrdinalIgnoreCase);

        foreach (string subDir in Directory.EnumerateDirectories(_tempEditRootDirectory))
        {
            if (activeDirs.Contains(Path.GetFullPath(subDir)))
            {
                continue;
            }

            if (TrySecureDeleteDirectory(subDir))
            {
                removed++;
            }
        }

        return removed;
    }

    public async Task<BuiltInRemoteFileDocument> OpenForBuiltInEditAsync(
        string sessionId,
        ISftpClient sftpClient,
        string remotePath,
        bool createBackupOnSave = false,
        CancellationToken ct = default)
    {
        ActiveEditEntry entry = await DownloadIntoProtectedTempAsync(
            sessionId, sftpClient, remotePath, watchExternally: false, createBackupOnSave, ct).ConfigureAwait(false);

        byte[] bytes = await File.ReadAllBytesAsync(entry.LocalPath, ct).ConfigureAwait(false);
        (string text, bool usesCrLf, bool hasBom) = DecodeUtf8Document(bytes);
        return new BuiltInRemoteFileDocument(entry.ToHandle(), text, usesCrLf, hasBom);
    }

    public async Task SaveBuiltInEditAsync(
        string editId,
        string content,
        bool usesCrLf,
        bool hasUtf8Bom,
        bool createBackup,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_activeEdits.TryGetValue(editId, out ActiveEditEntry? entry))
        {
            throw new KeyNotFoundException($"Remote edit session '{editId}' was not found.");
        }

        entry.CreateBackupOnSave = createBackup;
        string normalized = NormalizeLineEndings(content ?? string.Empty, usesCrLf);
        byte[] encoded = EncodeUtf8Document(normalized, hasUtf8Bom);

        await entry.SyncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await File.WriteAllBytesAsync(entry.LocalPath, encoded, ct).ConfigureAwait(false);
            _aclProtector?.ProtectFile(entry.LocalPath);
            await UploadAtomicLockedAsync(entry, ct).ConfigureAwait(false);
        }
        finally
        {
            entry.SyncGate.Release();
        }
    }

    public async Task<RemoteFileEditHandle> OpenForExternalEditAsync(
        string sessionId,
        ISftpClient sftpClient,
        string remotePath,
        bool createBackupOnSave = false,
        CancellationToken ct = default)
    {
        ActiveEditEntry entry = await DownloadIntoProtectedTempAsync(
            sessionId, sftpClient, remotePath, watchExternally: true, createBackupOnSave, ct).ConfigureAwait(false);

        AttachFileWatcher(entry);
        return entry.ToHandle();
    }

    public async Task CloseEditSessionAsync(string editId)
    {
        if (!_activeEdits.TryRemove(editId, out ActiveEditEntry? entry))
        {
            return;
        }

        await DisposeEditEntryAsync(entry).ConfigureAwait(false);
        EmitEvent(entry, RemoteEditSyncState.Closed, "Temp edit cleaned up.");
    }

    public async Task CleanupSessionAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        List<string> matchingIds = _activeEdits.Values
            .Where(e => string.Equals(e.SessionId, sessionId, StringComparison.Ordinal))
            .Select(e => e.EditId)
            .ToList();

        foreach (string editId in matchingIds)
        {
            await CloseEditSessionAsync(editId).ConfigureAwait(false);
        }

        if (_sessionDirectories.TryRemove(sessionId, out string? sessionDir))
        {
            _ = TrySecureDeleteDirectory(sessionDir);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (string editId in _activeEdits.Keys.ToArray())
        {
            await CloseEditSessionAsync(editId).ConfigureAwait(false);
        }

        foreach (KeyValuePair<string, string> kv in _sessionDirectories.ToArray())
        {
            if (_sessionDirectories.TryRemove(kv.Key, out string? dir))
            {
                _ = TrySecureDeleteDirectory(dir);
            }
        }
    }

    public static string SanitizeTempFileName(string remotePath)
    {
        string rawName = RemotePathHelper.GetRemoteFileName(remotePath);
        if (string.IsNullOrWhiteSpace(rawName) || rawName is "/" or "." or "..")
        {
            return "remote-file.txt";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(Math.Min(rawName.Length, MaxFileNameLength));
        foreach (char c in rawName)
        {
            if (sb.Length >= MaxFileNameLength)
            {
                break;
            }

            if (c < 0x20 || c is '/' or '\\' or ':' || Array.IndexOf(invalid, c) >= 0)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return "remote-file.txt";
        }

        if (IsWindowsReservedFileName(cleaned))
        {
            cleaned = "file_" + cleaned;
        }

        return cleaned;
    }

    public static string SanitizeSessionSegment(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var sb = new StringBuilder(Math.Min(sessionId.Length, 32));
        foreach (char c in sessionId)
        {
            if (sb.Length >= 32)
            {
                break;
            }

            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        string prefix = sb.ToString().Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(prefix) || prefix is "." or ".." || IsWindowsReservedFileName(prefix))
        {
            prefix = "sess_" + prefix;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sessionId));
        string suffix = Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
        return $"{prefix}_{suffix}";
    }

    private static bool IsWindowsReservedFileName(string name)
    {
        int firstDot = name.IndexOf('.');
        string firstStem = firstDot >= 0 ? name[..firstDot] : name;
        return WindowsReservedNames.Contains(firstStem);
    }

    private string EnsureProtectedSessionDirectory(string sessionId)
    {
        Directory.CreateDirectory(_tempEditRootDirectory);
        _aclProtector?.ProtectDirectory(_tempEditRootDirectory);

        return _sessionDirectories.GetOrAdd(sessionId, id =>
        {
            string sessionDir = Path.Combine(_tempEditRootDirectory, SanitizeSessionSegment(id));
            Directory.CreateDirectory(sessionDir);
            _aclProtector?.ProtectDirectory(sessionDir);
            return sessionDir;
        });
    }

    private async Task<ActiveEditEntry> DownloadIntoProtectedTempAsync(
        string sessionId,
        ISftpClient sftpClient,
        string remotePath,
        bool watchExternally,
        bool createBackupOnSave,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(sftpClient);

        string normalizedRemote = RemotePathHelper.NormalizeRemotePath(remotePath);
        string sessionDir = EnsureProtectedSessionDirectory(sessionId);
        string editId = $"edit-{Guid.NewGuid():N}";
        string editDir = Path.Combine(sessionDir, editId);
        Directory.CreateDirectory(editDir);
        _aclProtector?.ProtectDirectory(editDir);

        string safeName = SanitizeTempFileName(normalizedRemote);
        string localPath = Path.Combine(editDir, safeName);

        var entry = new ActiveEditEntry(
            editId, sessionId, sftpClient, normalizedRemote, localPath, editDir, safeName, watchExternally, createBackupOnSave);

        EmitEvent(entry, RemoteEditSyncState.Downloading, $"Downloading {safeName}...");
        try
        {
            await sftpClient.DownloadFileAsync(normalizedRemote, localPath, resumeOffset: 0, progress: null, ct)
                .ConfigureAwait(false);
            _aclProtector?.ProtectFile(localPath);
            entry.LastSyncedHash = await ComputeFileSha256Async(localPath, ct).ConfigureAwait(false);
            _activeEdits[editId] = entry;
            EmitEvent(entry, RemoteEditSyncState.Ready, $"Ready: {safeName}");
            return entry;
        }
        catch
        {
            _ = TrySecureDeleteDirectory(editDir);
            throw;
        }
    }

    private void EmitEvent(ActiveEditEntry entry, RemoteEditSyncState state, string? message) =>
        SyncStateChanged?.Invoke(new RemoteEditSyncEvent(
            entry.EditId, entry.SessionId, entry.RemotePath, entry.LocalPath, state, message));
}
