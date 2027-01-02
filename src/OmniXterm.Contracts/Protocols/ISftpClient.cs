namespace OmniXterm.Contracts.Protocols;

public sealed record RemoteFileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsSymlink,
    string? SymlinkTarget,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    uint UnixPermissions,
    string Owner,
    string Group)
{
    public bool IsHidden => Name.Length > 0 && Name[0] == '.';

    public string SymbolicPermissions =>
        UnixPermissionsFormatter.Format(UnixPermissions, IsDirectory, IsSymlink);
}

public sealed record RemoteFileSearchOptions(
    string Pattern,
    bool UseGlob = true,
    bool IgnoreCase = true,
    int MaxDepth = 16,
    int MaxResults = 1_000,
    int MaxVisitedEntries = 50_000,
    bool IncludeDirectories = true,
    bool FollowSymlinks = false);

public static class UnixPermissionsFormatter
{
    public static string Format(uint unixPermissions, bool isDirectory, bool isSymlink)
    {
        Span<char> chars = stackalloc char[10];
        chars[0] = isSymlink ? 'l' : isDirectory ? 'd' : '-';

        chars[1] = (unixPermissions & 0x0100) != 0 ? 'r' : '-';
        chars[2] = (unixPermissions & 0x0080) != 0 ? 'w' : '-';
        chars[3] = FormatExecBit((unixPermissions & 0x0040) != 0, (unixPermissions & 0x0800) != 0, 's', 'S');

        chars[4] = (unixPermissions & 0x0020) != 0 ? 'r' : '-';
        chars[5] = (unixPermissions & 0x0010) != 0 ? 'w' : '-';
        chars[6] = FormatExecBit((unixPermissions & 0x0008) != 0, (unixPermissions & 0x0400) != 0, 's', 'S');

        chars[7] = (unixPermissions & 0x0004) != 0 ? 'r' : '-';
        chars[8] = (unixPermissions & 0x0002) != 0 ? 'w' : '-';
        chars[9] = FormatExecBit((unixPermissions & 0x0001) != 0, (unixPermissions & 0x0200) != 0, 't', 'T');

        return new string(chars);
    }

    private static char FormatExecBit(bool execBit, bool specialBit, char lowerSpecial, char upperSpecial)
    {
        if (specialBit)
        {
            return execBit ? lowerSpecial : upperSpecial;
        }

        return execBit ? 'x' : '-';
    }
}

public interface ISftpClient : IAsyncDisposable
{
    bool IsConnected { get; }

    Task<string> GetWorkingDirectoryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RemoteFileEntry>> ListDirectoryAsync(string remotePath, CancellationToken ct = default);

    Task CreateDirectoryAsync(string remotePath, CancellationToken ct = default);

    Task CreateDirectoryAsync(string remotePath, bool recursive, CancellationToken ct = default);

    Task RenameAsync(string oldPath, string newPath, CancellationToken ct = default);

    Task DeleteAsync(string remotePath, bool recursive, CancellationToken ct = default);

    Task ChangePermissionsAsync(string remotePath, uint octalMode, bool recursive, CancellationToken ct = default);

    Task ChangeOwnerAsync(
        string remotePath,
        int? userId,
        int? groupId,
        bool recursive = false,
        CancellationToken ct = default);

    Task<RemoteFileEntry?> TryStatAsync(
        string remotePath,
        bool followSymlinks = true,
        CancellationToken ct = default);

    Task<bool> ExistsAsync(string remotePath, CancellationToken ct = default);

    Task<string?> ReadLinkAsync(string remotePath, CancellationToken ct = default);

    Task<Stream> OpenReadAsync(string remotePath, long offset = 0, CancellationToken ct = default);

    Task<Stream> OpenWriteAsync(
        string remotePath,
        long offset = 0,
        bool truncate = true,
        CancellationToken ct = default);

    Task UploadFileAsync(
        string localPath,
        string remotePath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default);

    Task DownloadFileAsync(
        string remotePath,
        string localPath,
        long resumeOffset,
        IProgress<long>? progress,
        CancellationToken ct = default);

    Task UploadDirectoryAsync(
        string localDirectory,
        string remoteDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task DownloadDirectoryAsync(
        string remoteDirectory,
        string localDirectory,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<RemoteFileEntry>> SearchAsync(
        string rootRemotePath,
        RemoteFileSearchOptions options,
        CancellationToken ct = default);
}

public interface IScpClient : IAsyncDisposable
{
    bool IsConnected { get; }

    Task UploadFileAsync(
        string localPath,
        string remotePath,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task DownloadFileAsync(
        string remotePath,
        string localPath,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task UploadStreamAsync(
        Stream source,
        string remotePath,
        IProgress<long>? progress = null,
        CancellationToken ct = default);

    Task DownloadStreamAsync(
        string remotePath,
        Stream destination,
        IProgress<long>? progress = null,
        CancellationToken ct = default);
}
