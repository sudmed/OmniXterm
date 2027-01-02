using System.Globalization;
using Avalonia.Media;
using OmniXterm.Contracts.Protocols;
using OmniXterm.UI.Icons;

namespace OmniXterm.UI.ViewModels.Sftp;

public sealed class SftpFileItemViewModel
{
    private static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#DCAD54"));
    private static readonly IBrush SymlinkBrush = new SolidColorBrush(Color.Parse("#56B6C2"));
    private static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#C9D1D9"));

    private SftpFileItemViewModel(
        string name,
        string fullPath,
        bool isDirectory,
        bool isSymlink,
        string? symlinkTarget,
        long sizeBytes,
        DateTimeOffset lastModifiedUtc,
        uint unixPermissions,
        string owner,
        string group,
        bool isLocal,
        bool isParentLink = false)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        IsSymlink = isSymlink;
        SymlinkTarget = symlinkTarget;
        SizeBytes = sizeBytes;
        LastModifiedUtc = lastModifiedUtc;
        UnixPermissions = unixPermissions;
        Owner = owner;
        Group = group;
        IsLocal = isLocal;
        IsParentLink = isParentLink;
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public bool IsSymlink { get; }

    public string? SymlinkTarget { get; }

    public long SizeBytes { get; }

    public DateTimeOffset LastModifiedUtc { get; }

    public uint UnixPermissions { get; }

    public string Owner { get; }

    public string Group { get; }

    public bool IsLocal { get; }

    public bool IsParentLink { get; }

    public bool IsHidden => !IsParentLink && Name.Length > 0 && Name[0] == '.';

    public string DisplayName => IsSymlink && !string.IsNullOrWhiteSpace(SymlinkTarget)
        ? $"{Name} -> {SymlinkTarget}"
        : Name;

    public string SizeDisplay => IsParentLink
        ? string.Empty
        : IsDirectory
            ? "<DIR>"
            : FormatByteSize(SizeBytes);

    public string ModifiedDisplay => IsParentLink || LastModifiedUtc == DateTimeOffset.MinValue
        ? string.Empty
        : LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public string PermissionsDisplay => IsParentLink || IsLocal
        ? string.Empty
        : UnixPermissionsFormatter.Format(UnixPermissions, IsDirectory, IsSymlink);

    public string OctalPermissions => Convert.ToString(UnixPermissions & 0x0FFF, 8).PadLeft(4, '0');

    public string OwnerDisplay => IsParentLink || IsLocal
        ? string.Empty
        : string.IsNullOrEmpty(Group) ? Owner : $"{Owner}:{Group}";

    public StreamGeometry IconGeometry => IsDirectory
        ? VectorIcons.FolderClosed
        : IsSymlink
            ? VectorIcons.FileSymlink
            : VectorIcons.FileDocument;

    public IBrush IconBrush => IsDirectory
        ? FolderBrush
        : IsSymlink
            ? SymlinkBrush
            : FileBrush;

    public static SftpFileItemViewModel FromRemote(RemoteFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new SftpFileItemViewModel(
            entry.Name,
            entry.FullPath,
            entry.IsDirectory,
            entry.IsSymlink,
            entry.SymlinkTarget,
            entry.SizeBytes,
            entry.LastModifiedUtc,
            entry.UnixPermissions,
            entry.Owner,
            entry.Group,
            isLocal: false);
    }

    public static SftpFileItemViewModel FromLocal(FileSystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        bool isDir = info is DirectoryInfo;
        long size = info is FileInfo fi ? fi.Length : 0;
        bool isSymlink = !string.IsNullOrEmpty(info.LinkTarget);
        var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);

        return new SftpFileItemViewModel(
            info.Name,
            info.FullName,
            isDir,
            isSymlink,
            info.LinkTarget,
            size,
            modified,
            unixPermissions: 0,
            owner: string.Empty,
            group: string.Empty,
            isLocal: true);
    }

    public static SftpFileItemViewModel CreateParentEntry(string parentPath, bool isLocal) =>
        new(
            "..",
            parentPath,
            isDirectory: true,
            isSymlink: false,
            symlinkTarget: null,
            sizeBytes: 0,
            lastModifiedUtc: DateTimeOffset.MinValue,
            unixPermissions: 0,
            owner: string.Empty,
            group: string.Empty,
            isLocal: isLocal,
            isParentLink: true);

    public static string FormatByteSize(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : string.Format(CultureInfo.InvariantCulture, "{0:0.#} {1}", value, units[unit]);
    }
}
