using OmniXterm.Contracts.Security;

namespace OmniXterm.Terminal.Core.Scrollback;

public static class ScrollbackSecurityDefaults
{
    private static IUserOnlyPathAclProtector? _aclProtector;
    private static string? _defaultSpillDirectory;

    public static IUserOnlyPathAclProtector? CurrentAclProtector => Volatile.Read(ref _aclProtector);

    public static void RegisterAclProtector(IUserOnlyPathAclProtector? protector)
    {
        Volatile.Write(ref _aclProtector, protector);
    }

    public static void SetDefaultSpillDirectory(string? directory)
    {
        string? validated = string.IsNullOrWhiteSpace(directory)
            ? null
            : DiskSpillStorage.ResolveAndValidateDirectory(directory);
        Volatile.Write(ref _defaultSpillDirectory, validated);
    }

    public static string GetDefaultSpillDirectory()
    {
        string? configured = Volatile.Read(ref _defaultSpillDirectory);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return Path.Combine(Path.GetTempPath(), "OmniXterm", "scrollback");
    }

    public static void ProtectDirectory(string directoryPath, IUserOnlyPathAclProtector? protectorOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                directoryPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }

        IUserOnlyPathAclProtector? protector = protectorOverride ?? CurrentAclProtector;
        protector?.ProtectDirectory(directoryPath);
    }

    public static void ProtectFile(string filePath, IUserOnlyPathAclProtector? protectorOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        IUserOnlyPathAclProtector? protector = protectorOverride ?? CurrentAclProtector;
        protector?.ProtectFile(filePath);
    }
}
