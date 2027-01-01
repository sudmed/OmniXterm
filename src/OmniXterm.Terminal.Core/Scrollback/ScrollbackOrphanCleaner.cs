namespace OmniXterm.Terminal.Core.Scrollback;

public static class ScrollbackOrphanCleaner
{
    public const string SpillFileExtension = ".oxsb";
    public const string SpillFileSearchPattern = "*.oxsb";

    public static int CleanupOrphanFiles(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(directory, SpillFileSearchPattern, SearchOption.TopDirectoryOnly);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }

        int deletedCount = 0;
        foreach (string filePath in candidates)
        {
            if (!filePath.EndsWith(SpillFileExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryDeleteUnlockedSpillFile(filePath))
            {
                deletedCount++;
            }
        }

        return deletedCount;
    }

    private static bool TryDeleteUnlockedSpillFile(string filePath)
    {
        try
        {
            using var exclusiveProbe = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return !File.Exists(filePath) || DiskSpillStorage.TryDeleteFile(filePath);
    }
}
