namespace OmniXterm.UI.Platform;

public sealed record PortableRuntimePaths(
    bool IsPortableMode,
    string BaseDirectory,
    string DataDirectory)
{
    public const string PortableMarkerFileName = "portable.marker";

    public static PortableRuntimePaths Resolve(string? baseDirectory = null)
    {
        string resolvedBaseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);

        string markerPath = Path.Combine(resolvedBaseDir, PortableMarkerFileName);
        bool isPortable = File.Exists(markerPath);

        string dataDirectory = isPortable
            ? Path.Combine(resolvedBaseDir, "data")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "OmniXterm");

        return new PortableRuntimePaths(isPortable, resolvedBaseDir, dataDirectory);
    }

    public string ScrollbackDirectory
    {
        get
        {
            if (IsPortableMode)
            {
                return Path.Combine(DataDirectory, "scrollback");
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string baseRoot = string.IsNullOrWhiteSpace(localAppData)
                ? Path.GetTempPath()
                : localAppData;
            return Path.Combine(baseRoot, "OmniXterm", "scrollback");
        }
    }

    public void EnsureDataDirectoryCreated()
    {
        Directory.CreateDirectory(DataDirectory);
    }
}
