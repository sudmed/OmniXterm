namespace OmniXterm.Contracts;

public enum ThemeMode
{
    Dark = 0,
    Light = 1,
    System = 2,
}

public sealed record WindowChromeOptions(ThemeMode Theme, bool UseDarkTitleBar);
