namespace OmniXterm.Core.Security;

internal static class VaultFileBackupStorage
{
    public const int MaxRollingBackups = 3;

    public static void WriteAtomically(string targetPath, ReadOnlySpan<byte> data, bool rotateBackups)
    {
        var fullPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteTempFile(tempPath, data);
            CommitTempFile(tempPath, fullPath, rotateBackups);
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

    public static void PurgeAllBackups(string vaultFilePath)
    {
        var fullPath = Path.GetFullPath(vaultFilePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        var fileName = Path.GetFileName(fullPath);
        var pattern = $"{fileName}.bak*";
        foreach (var backupPath in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly))
        {
            File.Delete(backupPath);
        }
    }

    private static void WriteTempFile(string tempPath, ReadOnlySpan<byte> data)
    {
        using var stream = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.WriteThrough);
        stream.Write(data);
        stream.Flush(flushToDisk: true);
    }

    private static void CommitTempFile(string tempPath, string targetPath, bool rotateBackups)
    {
        if (!rotateBackups || !File.Exists(targetPath))
        {
            File.Move(tempPath, targetPath, overwrite: true);
            return;
        }

        for (var index = MaxRollingBackups - 1; index >= 1; index--)
        {
            var sourceBackup = GetBackupPath(targetPath, index);
            if (File.Exists(sourceBackup))
            {
                File.Move(sourceBackup, GetBackupPath(targetPath, index + 1), overwrite: true);
            }
        }

        var firstBackup = GetBackupPath(targetPath, 1);
        File.Replace(tempPath, targetPath, firstBackup, ignoreMetadataErrors: true);
    }

    private static string GetBackupPath(string targetPath, int index) => $"{targetPath}.bak{index}";
}
