using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;

namespace OmniXterm.Protocols.Ssh.Sftp;

public sealed partial class RemoteFileEditSyncService
{
    private static async Task DisposeEditEntryAsync(ActiveEditEntry entry)
    {
        entry.IsClosed = true;
        Task? pendingDebounce;
        lock (entry.DebounceGate)
        {
            entry.PendingDebounceCts?.Cancel();
            entry.PendingDebounceCts?.Dispose();
            entry.PendingDebounceCts = null;
            pendingDebounce = entry.ActiveDebounceTask;
            entry.ActiveDebounceTask = null;
        }

        if (entry.Watcher is not null)
        {
            entry.Watcher.EnableRaisingEvents = false;
            entry.Watcher.Dispose();
            entry.Watcher = null;
        }

        if (pendingDebounce is not null)
        {
            try
            {
                await pendingDebounce.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ignoring debounce task fault during edit cleanup: {ex.Message}");
            }
        }

        await entry.SyncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _ = TrySecureDeleteDirectory(entry.LocalDirectory);
        }
        finally
        {
            entry.SyncGate.Release();
            entry.SyncGate.Dispose();
        }
    }

    private static bool TrySecureDeleteDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return false;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
            {
                TryWipeAndDeleteFile(file);
            }

            Directory.Delete(directoryPath, recursive: true);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Best-effort temp edit directory cleanup failed for '{directoryPath}': {ex.Message}");
            return false;
        }
    }

    private static void TryWipeAndDeleteFile(string filePath)
    {
        try
        {
            File.SetAttributes(filePath, FileAttributes.Normal);
            long length = new FileInfo(filePath).Length;
            if (length > 0)
            {
                byte[] zeros = new byte[(int)Math.Min(length, WipeBufferSize)];
                try
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Write, FileShare.None);
                    long remaining = length;
                    while (remaining > 0)
                    {
                        int chunk = (int)Math.Min(remaining, zeros.Length);
                        fs.Write(zeros, 0, chunk);
                        remaining -= chunk;
                    }

                    fs.Flush(flushToDisk: true);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(zeros);
                }
            }

            File.Delete(filePath);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Best-effort secure wipe failed for '{filePath}': {ex.Message}");
        }
    }

    private static (string Text, bool UsesCrLf, bool HasBom) DecodeUtf8Document(byte[] bytes)
    {
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        int offset = hasBom ? 3 : 0;
        string text = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        bool usesCrLf = text.Contains("\r\n", StringComparison.Ordinal);
        return (text, usesCrLf, hasBom);
    }

    private static string NormalizeLineEndings(string content, bool usesCrLf)
    {
        string lf = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        return usesCrLf ? lf.Replace("\n", "\r\n", StringComparison.Ordinal) : lf;
    }

    private static byte[] EncodeUtf8Document(string content, bool hasUtf8Bom)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasUtf8Bom);
        byte[] preamble = encoding.GetPreamble();
        byte[] body = encoding.GetBytes(content);
        if (preamble.Length == 0)
        {
            return body;
        }

        byte[] combined = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, combined, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, combined, preamble.Length, body.Length);
        return combined;
    }

    private sealed class ActiveEditEntry(
        string editId,
        string sessionId,
        ISftpClient sftpClient,
        string remotePath,
        string localPath,
        string localDirectory,
        string safeFileName,
        bool isExternalWatched,
        bool createBackupOnSave)
    {
        public string EditId { get; } = editId;
        public string SessionId { get; } = sessionId;
        public ISftpClient SftpClient { get; } = sftpClient;
        public string RemotePath { get; } = remotePath;
        public string LocalPath { get; } = localPath;
        public string LocalDirectory { get; } = localDirectory;
        public string SafeFileName { get; } = safeFileName;
        public bool IsExternalWatched { get; } = isExternalWatched;
        public bool CreateBackupOnSave { get; set; } = createBackupOnSave;
        public SemaphoreSlim SyncGate { get; } = new(1, 1);
        public object DebounceGate { get; } = new();
        public CancellationTokenSource? PendingDebounceCts { get; set; }
        public Task? ActiveDebounceTask { get; set; }
        public FileSystemWatcher? Watcher { get; set; }
        public byte[]? LastSyncedHash { get; set; }
        public volatile bool IsClosed;

        public RemoteFileEditHandle ToHandle() => new(
            EditId, SessionId, RemotePath, LocalPath, LocalDirectory, IsExternalWatched, CreateBackupOnSave);
    }
}
