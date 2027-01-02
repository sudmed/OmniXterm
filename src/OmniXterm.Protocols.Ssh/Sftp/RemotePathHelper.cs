namespace OmniXterm.Protocols.Ssh.Sftp;

public static class RemotePathHelper
{
    private const int MaxUniqueRenameAttempts = 10_000;

    public static string NormalizeRemotePath(string remotePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remotePath);
        if (remotePath.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("Remote path must not contain null characters.", nameof(remotePath));
        }

        string trimmed = remotePath.Trim();
        bool isAbsolute = trimmed.StartsWith('/');
        string[] rawParts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(rawParts.Length);

        foreach (string part in rawParts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..")
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (!isAbsolute)
                {
                    stack.Add("..");
                }

                continue;
            }

            stack.Add(part);
        }

        if (isAbsolute)
        {
            return stack.Count == 0 ? "/" : "/" + string.Join('/', stack);
        }

        return stack.Count == 0 ? "." : string.Join('/', stack);
    }

    public static string CombineRemotePath(string basePath, string childPath)
    {
        string normalizedBase = NormalizeRemotePath(basePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(childPath);
        if (childPath.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("Child path must not contain null characters.", nameof(childPath));
        }

        string trimmedChild = childPath.TrimStart('/');
        if (trimmedChild.Length == 0)
        {
            return normalizedBase;
        }

        string combined = normalizedBase == "/"
            ? "/" + trimmedChild
            : normalizedBase + "/" + trimmedChild;
        return NormalizeRemotePath(combined);
    }

    public static string GetRemoteParentPath(string remotePath)
    {
        string normalized = NormalizeRemotePath(remotePath);
        if (normalized is "/" or ".")
        {
            return normalized;
        }

        int lastSlash = normalized.LastIndexOf('/');
        if (lastSlash < 0)
        {
            return ".";
        }

        return lastSlash == 0 ? "/" : normalized[..lastSlash];
    }

    public static string GetRemoteFileName(string remotePath)
    {
        string normalized = NormalizeRemotePath(remotePath);
        if (normalized == "/")
        {
            return "/";
        }

        int lastSlash = normalized.LastIndexOf('/');
        return lastSlash < 0 ? normalized : normalized[(lastSlash + 1)..];
    }

    public static void ValidateRemoteEntryName(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            throw new UnauthorizedAccessException("Path traversal detected: empty remote entry name.");
        }

        if (entryName.IndexOf('\0') >= 0
            || entryName is "." or ".."
            || entryName.IndexOf('/') >= 0
            || entryName.IndexOf('\\') >= 0
            || entryName.IndexOf(':') >= 0)
        {
            throw new UnauthorizedAccessException(
                $"Path traversal detected: unsafe remote entry name '{entryName}'.");
        }
    }

    public static string ResolveSafeLocalPath(string localRootDirectory, string remoteRelativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localRootDirectory);
        if (string.IsNullOrWhiteSpace(remoteRelativePath))
        {
            throw new UnauthorizedAccessException("Path traversal detected: empty remote relative path.");
        }

        if (remoteRelativePath.IndexOf('\0') >= 0
            || remoteRelativePath.StartsWith('/')
            || remoteRelativePath.StartsWith('\\')
            || Path.IsPathRooted(remoteRelativePath)
            || remoteRelativePath.IndexOf(':') >= 0)
        {
            throw new UnauthorizedAccessException(
                $"Path traversal detected: rooted or unsafe remote path '{remoteRelativePath}'.");
        }

        string[] segments = remoteRelativePath.Split(['/', '\\'], StringSplitOptions.None);
        foreach (string segment in segments)
        {
            ValidateRemoteEntryName(segment);
        }

        string fullRoot = Path.GetFullPath(localRootDirectory);
        string rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        string candidate = fullRoot;
        foreach (string segment in segments)
        {
            candidate = Path.Combine(candidate, segment);
        }

        string fullCandidate = Path.GetFullPath(candidate);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullCandidate.StartsWith(rootWithSep, comparison))
        {
            throw new UnauthorizedAccessException(
                $"Path traversal detected: resolved path escapes '{fullRoot}'.");
        }

        return fullCandidate;
    }

    public static bool MatchesPattern(string name, string pattern, bool useGlob, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(pattern);

        if (pattern.Length == 0 || (useGlob && pattern == "*"))
        {
            return true;
        }

        if (!useGlob)
        {
            StringComparison cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return name.Contains(pattern, cmp);
        }

        return MatchGlobLinear(name, pattern, ignoreCase);
    }

    public static async Task<string> GenerateUniquePathAsync(
        string originalPath,
        bool isRemotePath,
        Func<string, CancellationToken, Task<bool>> existsAsync,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalPath);
        ArgumentNullException.ThrowIfNull(existsAsync);

        (string directory, string stem, string extension, string sep) = SplitForRename(originalPath, isRemotePath);

        for (int index = 1; index <= MaxUniqueRenameAttempts; index++)
        {
            ct.ThrowIfCancellationRequested();
            string candidate = FormatRenamedPath(directory, stem, extension, sep, $" ({index})");
            if (!await existsAsync(candidate, ct).ConfigureAwait(false))
            {
                return candidate;
            }
        }

        string suffix = $" ({Guid.NewGuid():N})";
        return FormatRenamedPath(directory, stem, extension, sep, suffix);
    }

    private static (string Directory, string Stem, string Extension, string Separator) SplitForRename(
        string path,
        bool isRemotePath)
    {
        if (isRemotePath)
        {
            string normalized = NormalizeRemotePath(path);
            string dir = GetRemoteParentPath(normalized);
            string fileName = GetRemoteFileName(normalized);
            (string stem, string ext) = SplitFileName(fileName);
            return (dir, stem, ext, "/");
        }

        string fullPath = Path.GetFullPath(path);
        string localDir = Path.GetDirectoryName(fullPath) ?? string.Empty;
        string localName = Path.GetFileName(fullPath);
        (string localStem, string localExt) = SplitFileName(localName);
        return (localDir, localStem, localExt, Path.DirectorySeparatorChar.ToString());
    }

    private static (string Stem, string Extension) SplitFileName(string fileName)
    {
        int dotIndex = fileName.LastIndexOf('.');
        if (dotIndex <= 0)
        {
            return (fileName, string.Empty);
        }

        return (fileName[..dotIndex], fileName[dotIndex..]);
    }

    private static string FormatRenamedPath(
        string directory,
        string stem,
        string extension,
        string separator,
        string suffix)
    {
        string newName = stem + suffix + extension;
        if (string.IsNullOrEmpty(directory) || directory == ".")
        {
            return newName;
        }

        return directory.EndsWith(separator, StringComparison.Ordinal)
            ? directory + newName
            : directory + separator + newName;
    }

    private static bool MatchGlobLinear(string text, string pattern, bool ignoreCase)
    {
        int ti = 0;
        int pi = 0;
        int starIdx = -1;
        int matchIdx = 0;

        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || CharsEqual(text[ti], pattern[pi], ignoreCase)))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starIdx = pi++;
                matchIdx = ti;
            }
            else if (starIdx >= 0)
            {
                pi = starIdx + 1;
                ti = ++matchIdx;
            }
            else
            {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*')
        {
            pi++;
        }

        return pi == pattern.Length;
    }

    private static bool CharsEqual(char a, char b, bool ignoreCase) =>
        ignoreCase ? char.ToUpperInvariant(a) == char.ToUpperInvariant(b) : a == b;
}
