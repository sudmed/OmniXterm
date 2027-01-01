using System.Text;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Core.Sessions.OpenSsh;

public sealed class OpenSshConfigParser : IOpenSshConfigParser
{
    public const string VirtualFolderId = "openssh-config";
    public const string VirtualFolderName = "OpenSSH Config";
    private const int MaxIncludeDepth = 16;
    private const int MaxIncludedFiles = 256;
    private const long MaxTotalBytes = 32L * 1024 * 1024;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IProxyCommandTrustStore? _trustStore;

    public OpenSshConfigParser(IProxyCommandTrustStore? trustStore = null)
    {
        _trustStore = trustStore;
    }

    public static SessionFolder CreateVirtualFolder() =>
        new(
            Id: VirtualFolderId,
            ParentId: null,
            Name: VirtualFolderName,
            ColorHex: null,
            Overrides: null,
            IsReadOnly: true);

    public static OpenSshConfigSnapshot CreateEmptySnapshot() =>
        new(
            VirtualFolder: CreateVirtualFolder(),
            Sessions: Array.Empty<SessionDefinition>(),
            Warnings: Array.Empty<ImportWarning>(),
            LoadedAtUtc: DateTimeOffset.UtcNow);

    public async Task<OpenSshConfigSnapshot> ParseAsync(string configFilePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configFilePath);

        string fullPath = Path.GetFullPath(configFilePath);
        if (!File.Exists(fullPath))
        {
            return CreateEmptySnapshot();
        }

        string rootDir = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        var context = new ParseContext(rootDir);

        await ParseFileRecursiveAsync(fullPath, depth: 0, parentCondition: null, context, ct)
            .ConfigureAwait(false);

        var sessions = new List<SessionDefinition>(context.ConcreteHosts.Count);
        foreach (string alias in context.ConcreteHosts)
        {
            ct.ThrowIfCancellationRequested();
            SessionDefinition session = await OpenSshConfigDirectiveApplier
                .ResolveHostAsync(alias, VirtualFolderId, context.Blocks, _trustStore, context.Warnings, ct)
                .ConfigureAwait(false);
            sessions.Add(session);
        }

        return new OpenSshConfigSnapshot(
            VirtualFolder: CreateVirtualFolder(),
            Sessions: sessions,
            Warnings: context.Warnings,
            LoadedAtUtc: DateTimeOffset.UtcNow);
    }

    private static async Task ParseFileRecursiveAsync(
        string fullPath,
        int depth,
        OpenSshBlockCondition? parentCondition,
        ParseContext context,
        CancellationToken ct)
    {
        if (!TryEnterIncludeFile(fullPath, depth, context))
        {
            return;
        }

        try
        {
            string content = await ReadBoundedTextAsync(fullPath, context, ct).ConfigureAwait(false);
            context.FilesParsed++;
            await ParseLinesAsync(fullPath, content, depth, parentCondition, context, ct).ConfigureAwait(false);
        }
        finally
        {
            context.ActiveStack.Remove(fullPath);
        }
    }

    private static bool TryEnterIncludeFile(string fullPath, int depth, ParseContext context)
    {
        if (depth > MaxIncludeDepth)
        {
            context.Warnings.Add(new ImportWarning(fullPath, null, $"Include depth limit ({MaxIncludeDepth}) exceeded; skipped '{fullPath}'."));
            return false;
        }

        if (context.FilesParsed >= MaxIncludedFiles)
        {
            context.Warnings.Add(new ImportWarning(fullPath, null, $"Maximum included file count ({MaxIncludedFiles}) exceeded; skipped '{fullPath}'."));
            return false;
        }

        if (!File.Exists(fullPath))
        {
            return false;
        }

        if (!context.ActiveStack.Add(fullPath))
        {
            context.Warnings.Add(new ImportWarning(fullPath, null, $"Cyclic Include detected for '{fullPath}'; skipped to prevent infinite recursion."));
            return false;
        }

        return true;
    }

    private static async Task ParseLinesAsync(
        string fullPath,
        string content,
        int depth,
        OpenSshBlockCondition? parentCondition,
        ParseContext context,
        CancellationToken ct)
    {
        var currentBlock = new OpenSshConfigBlock(parentCondition ?? OpenSshBlockCondition.Unconditional);
        context.Blocks.Add(currentBlock);

        using var reader = new StringReader(content);
        int lineNumber = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;

            if (TryParseDirectiveLine(line, out string keyword, out string value))
            {
                currentBlock = await ProcessDirectiveLineAsync(
                    keyword, value, fullPath, lineNumber, depth, parentCondition, currentBlock, context, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<OpenSshConfigBlock> ProcessDirectiveLineAsync(
        string keyword,
        string value,
        string fullPath,
        int lineNumber,
        int depth,
        OpenSshBlockCondition? parentCondition,
        OpenSshConfigBlock currentBlock,
        ParseContext context,
        CancellationToken ct)
    {
        if (string.Equals(keyword, "Host", StringComparison.OrdinalIgnoreCase))
        {
            List<string> patterns = OpenSshConfigRuleMatcher.TokenizeArguments(value);
            RegisterConcreteHosts(patterns, context);
            var next = new OpenSshConfigBlock(new OpenSshBlockCondition(false, false, patterns, null, parentCondition));
            context.Blocks.Add(next);
            return next;
        }

        if (string.Equals(keyword, "Match", StringComparison.OrdinalIgnoreCase))
        {
            OpenSshBlockCondition condition = OpenSshConfigRuleMatcher.ParseMatchCondition(
                value, fullPath, lineNumber, parentCondition, context.Warnings);
            var next = new OpenSshConfigBlock(condition);
            context.Blocks.Add(next);
            return next;
        }

        if (string.Equals(keyword, "Include", StringComparison.OrdinalIgnoreCase))
        {
            if (!currentBlock.Condition.IsDisabled)
            {
                OpenSshBlockCondition? includeCondition = currentBlock.Condition.IsUnconditional
                    ? parentCondition
                    : currentBlock.Condition;
                await ProcessIncludeAsync(value, fullPath, lineNumber, depth, includeCondition, context, ct)
                    .ConfigureAwait(false);
            }

            return currentBlock;
        }

        currentBlock.Directives.Add(new OpenSshDirective(keyword, value, fullPath, lineNumber));
        return currentBlock;
    }

    private static async Task ProcessIncludeAsync(
        string rawIncludeValue,
        string sourceFile,
        int lineNumber,
        int depth,
        OpenSshBlockCondition? includeCondition,
        ParseContext context,
        CancellationToken ct)
    {
        List<string> patterns = OpenSshConfigRuleMatcher.TokenizeArguments(rawIncludeValue);
        foreach (string pattern in patterns)
        {
            int remainingBudget = Math.Max(0, MaxIncludedFiles - context.FilesParsed);
            IReadOnlyList<string> files = OpenSshConfigIncludeResolver.ExpandPattern(
                pattern,
                context.RootDirectory,
                remainingBudget,
                context.Warnings,
                sourceFile,
                lineNumber,
                ct);
            foreach (string includedFile in files)
            {
                await ParseFileRecursiveAsync(includedFile, depth + 1, includeCondition, context, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    private static void RegisterConcreteHosts(IReadOnlyList<string> patterns, ParseContext context)
    {
        for (int i = 0; i < patterns.Count; i++)
        {
            string pattern = patterns[i];
            if (OpenSshConfigRuleMatcher.IsConcreteHostAlias(pattern) && context.SeenHosts.Add(pattern))
            {
                context.ConcreteHosts.Add(pattern);
            }
        }
    }

    private static bool TryParseDirectiveLine(string line, out string keyword, out string value)
    {
        ReadOnlySpan<char> trimmed = line.AsSpan().Trim();
        if (trimmed.IsEmpty || trimmed[0] == '#')
        {
            keyword = string.Empty;
            value = string.Empty;
            return false;
        }

        int sep = 0;
        while (sep < trimmed.Length && !char.IsWhiteSpace(trimmed[sep]) && trimmed[sep] != '=')
        {
            sep++;
        }

        keyword = trimmed[..sep].ToString();
        ReadOnlySpan<char> rest = trimmed[sep..].TrimStart();
        if (!rest.IsEmpty && rest[0] == '=')
        {
            rest = rest[1..].TrimStart();
        }

        value = rest.ToString();
        return keyword.Length > 0;
    }

    private static async Task<string> ReadBoundedTextAsync(
        string fullPath,
        ParseContext context,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        long remaining = MaxTotalBytes - context.TotalBytesRead;
        if (remaining <= 0 || (stream.CanSeek && stream.Length > remaining))
        {
            throw new InvalidDataException(
                $"OpenSSH configuration exceeds maximum total size of {MaxTotalBytes} bytes.");
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            context.TotalBytesRead += read;
            if (context.TotalBytesRead > MaxTotalBytes)
            {
                throw new InvalidDataException(
                    $"OpenSSH configuration exceeds maximum total size of {MaxTotalBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private sealed class ParseContext(string rootDirectory)
    {
        public string RootDirectory { get; } = rootDirectory;
        public List<OpenSshConfigBlock> Blocks { get; } = [];
        public List<string> ConcreteHosts { get; } = [];
        public HashSet<string> SeenHosts { get; } = new(StringComparer.Ordinal);
        public List<ImportWarning> Warnings { get; } = [];
        public HashSet<string> ActiveStack { get; } = new(PathComparer);
        public int FilesParsed { get; set; }
        public long TotalBytesRead { get; set; }
    }
}
