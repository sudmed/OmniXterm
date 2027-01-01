using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

internal static class OpenSshConfigIncludeResolver
{
    private const int MaxVisitedDirectories = 512;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static IReadOnlyList<string> ExpandPattern(
        string rawPattern,
        string rootConfigDirectory,
        int maxMatches,
        List<ImportWarning> warnings,
        string sourceFile,
        int lineNumber,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawPattern) || maxMatches <= 0)
        {
            return Array.Empty<string>();
        }

        string trimmed = rawPattern.Trim();
        string expanded = ExpandHomeDirectory(trimmed);
        bool isRelative = !Path.IsPathRooted(expanded);
        string rootFull = Path.GetFullPath(rootConfigDirectory);
        string rootBoundary = NormalizeDirectoryPrefix(rootFull);
        string combined = isRelative ? Path.Combine(rootFull, expanded) : expanded;

        if (!ContainsWildcard(combined))
        {
            return ResolveLiteralPath(trimmed, combined, isRelative, rootBoundary, warnings, sourceFile, lineNumber);
        }

        return ResolveWildcardPath(
            trimmed, expanded, isRelative, rootFull, rootBoundary, maxMatches, warnings, sourceFile, lineNumber, ct);
    }

    private static IReadOnlyList<string> ResolveLiteralPath(
        string rawPattern,
        string combined,
        bool isRelative,
        string rootBoundary,
        List<ImportWarning> warnings,
        string sourceFile,
        int lineNumber)
    {
        string fullPath = Path.GetFullPath(combined);
        if (isRelative && !IsWithinDirectory(fullPath, rootBoundary))
        {
            warnings.Add(new ImportWarning(
                sourceFile,
                lineNumber,
                $"Rejected relative Include '{rawPattern}' that escapes the SSH config directory."));
            return Array.Empty<string>();
        }

        return File.Exists(fullPath) ? [fullPath] : Array.Empty<string>();
    }

    private static IReadOnlyList<string> ResolveWildcardPath(
        string rawPattern,
        string expanded,
        bool isRelative,
        string rootFull,
        string rootBoundary,
        int maxMatches,
        List<ImportWarning> warnings,
        string sourceFile,
        int lineNumber,
        CancellationToken ct)
    {
        string startDir;
        string remainder;
        if (isRelative)
        {
            startDir = rootFull;
            remainder = expanded;
        }
        else
        {
            string normalized = expanded.Replace('/', Path.DirectorySeparatorChar);
            string? pathRoot = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(pathRoot) || !Directory.Exists(pathRoot))
            {
                return Array.Empty<string>();
            }

            startDir = pathRoot;
            remainder = normalized[pathRoot.Length..];
        }

        string[] segments = remainder.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return Array.Empty<string>();
        }

        var state = new GlobState(isRelative ? rootBoundary : null, maxMatches, ct);
        ExpandSegments(startDir, segments, 0, state);
        EmitGlobWarnings(rawPattern, state, warnings, sourceFile, lineNumber);

        state.Results.Sort(StringComparer.Ordinal);
        return state.Results;
    }

    private static void EmitGlobWarnings(
        string rawPattern,
        GlobState state,
        List<ImportWarning> warnings,
        string sourceFile,
        int lineNumber)
    {
        if (state.Escaped)
        {
            warnings.Add(new ImportWarning(
                sourceFile,
                lineNumber,
                $"Rejected relative Include pattern '{rawPattern}' that escapes the SSH config directory."));
        }

        if (state.Truncated)
        {
            warnings.Add(new ImportWarning(
                sourceFile,
                lineNumber,
                $"Include pattern '{rawPattern}' exceeded safe traversal limit; results truncated."));
        }
    }

    private static void ExpandSegments(string currentDir, string[] segments, int index, GlobState state)
    {
        state.CancellationToken.ThrowIfCancellationRequested();
        if (state.Truncated || !Directory.Exists(currentDir))
        {
            return;
        }

        if (!TryMarkVisitedDirectory(currentDir, index, state))
        {
            return;
        }

        string segment = segments[index];
        if (index == segments.Length - 1)
        {
            EnumerateMatchingFiles(currentDir, segment, state);
            return;
        }

        if (!ContainsWildcard(segment))
        {
            string nextDir = Path.GetFullPath(Path.Combine(currentDir, segment));
            if (state.BoundaryPrefix is not null && !IsWithinDirectory(nextDir, state.BoundaryPrefix))
            {
                state.Escaped = true;
                return;
            }

            ExpandSegments(nextDir, segments, index + 1, state);
            return;
        }

        EnumerateMatchingDirectories(currentDir, segment, segments, index, state);
    }

    private static bool TryMarkVisitedDirectory(string currentDir, int index, GlobState state)
    {
        if (state.VisitedDirectories.Count >= MaxVisitedDirectories)
        {
            state.Truncated = true;
            return false;
        }

        string canonicalDir = ResolveCanonicalPath(currentDir);
        return state.VisitedDirectories.Add($"{index}|{canonicalDir}");
    }

    private static void EnumerateMatchingFiles(string currentDir, string pattern, GlobState state)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(currentDir))
            {
                state.CancellationToken.ThrowIfCancellationRequested();
                string fileName = Path.GetFileName(file);
                if (!OpenSshConfigRuleMatcher.WildcardMatch(fileName, pattern))
                {
                    continue;
                }

                string fullPath = Path.GetFullPath(file);
                if (state.BoundaryPrefix is not null && !IsWithinDirectory(fullPath, state.BoundaryPrefix))
                {
                    state.Escaped = true;
                    continue;
                }

                if (state.Results.Count >= state.MaxMatches)
                {
                    state.Truncated = true;
                    return;
                }

                state.Results.Add(fullPath);
            }
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
    }

    private static void EnumerateMatchingDirectories(
        string currentDir,
        string segment,
        string[] segments,
        int index,
        GlobState state)
    {
        try
        {
            string[] subDirs = Directory.GetDirectories(currentDir);
            Array.Sort(subDirs, StringComparer.Ordinal);
            foreach (string subDir in subDirs)
            {
                state.CancellationToken.ThrowIfCancellationRequested();
                if (state.Truncated)
                {
                    return;
                }

                string dirName = Path.GetFileName(subDir);
                if (!OpenSshConfigRuleMatcher.WildcardMatch(dirName, segment))
                {
                    continue;
                }

                string fullSubDir = Path.GetFullPath(subDir);
                if (state.BoundaryPrefix is not null && !IsWithinDirectory(fullSubDir, state.BoundaryPrefix))
                {
                    state.Escaped = true;
                    continue;
                }

                ExpandSegments(fullSubDir, segments, index + 1, state);
            }
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
    }

    private static string ResolveCanonicalPath(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
            return Path.GetFullPath(target?.FullName ?? info.FullName);
        }
        catch (IOException)
        {
            return Path.GetFullPath(directory);
        }
        catch (UnauthorizedAccessException)
        {
            return Path.GetFullPath(directory);
        }
    }

    private static string NormalizeDirectoryPrefix(string directory)
    {
        string full = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }

    private static bool IsWithinDirectory(string candidateFullPath, string normalizedRootPrefix)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string rootWithoutSlash = normalizedRootPrefix.TrimEnd(Path.DirectorySeparatorChar);
        return candidateFullPath.Equals(rootWithoutSlash, comparison) ||
               candidateFullPath.StartsWith(normalizedRootPrefix, comparison);
    }

    private static string ExpandHomeDirectory(string path)
    {
        if (path == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (path.StartsWith("~/", StringComparison.Ordinal) ||
            path.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, path[2..]);
        }

        return path;
    }

    private static bool ContainsWildcard(string path) =>
        path.Contains('*', StringComparison.Ordinal) ||
        path.Contains('?', StringComparison.Ordinal);

    private sealed class GlobState(string? boundaryPrefix, int maxMatches, CancellationToken ct)
    {
        public string? BoundaryPrefix { get; } = boundaryPrefix;
        public int MaxMatches { get; } = maxMatches;
        public CancellationToken CancellationToken { get; } = ct;
        public HashSet<string> VisitedDirectories { get; } = new(PathComparer);
        public List<string> Results { get; } = [];
        public bool Truncated { get; set; }
        public bool Escaped { get; set; }
    }
}
