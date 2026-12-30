using OmniXterm.Contracts;

namespace OmniXterm.Core;

public static class AppMetadata
{
    public const string ProductName = "OmniXterm";

    public const int MinimumWindowsBuild = 19041;

    public static WindowChromeOptions DefaultChromeOptions { get; } =
        new(ThemeMode.Dark, UseDarkTitleBar: true);

    public static string FormatWindowTitle(string? activeSessionName = null)
    {
        return string.IsNullOrWhiteSpace(activeSessionName)
            ? ProductName
            : $"{activeSessionName} - {ProductName}";
    }
}
