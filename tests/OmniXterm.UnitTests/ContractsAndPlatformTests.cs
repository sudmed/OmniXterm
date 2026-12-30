using OmniXterm.Contracts;
using OmniXterm.UI.Platform;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class ContractsAndPlatformTests
{
    [Fact]
    public void TerminalSize_Default_Is_Valid_120x30()
    {
        TerminalSize size = TerminalSize.Default;

        Assert.Equal(120, size.Columns);
        Assert.Equal(30, size.Rows);
        Assert.True(size.IsValid);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(80, 24, true)]
    [InlineData(0, 24, false)]
    [InlineData(80, 0, false)]
    [InlineData(-1, 24, false)]
    [InlineData(80, -1, false)]
    public void TerminalSize_IsValid_Handles_Boundary_Values(int columns, int rows, bool expectedValid)
    {
        var size = new TerminalSize(columns, rows);

        Assert.Equal(expectedValid, size.IsValid);
    }

    [Fact]
    public void WindowChromeOptions_And_SessionDescriptor_Support_Value_Equality()
    {
        var darkChrome = new WindowChromeOptions(ThemeMode.Dark, UseDarkTitleBar: true);
        WindowChromeOptions lightChrome = darkChrome with { Theme = ThemeMode.Light, UseDarkTitleBar = false };

        Assert.Equal(ThemeMode.Dark, darkChrome.Theme);
        Assert.True(darkChrome.UseDarkTitleBar);
        Assert.Equal(ThemeMode.Light, lightChrome.Theme);
        Assert.False(lightChrome.UseDarkTitleBar);
        Assert.NotEqual(darkChrome, lightChrome);

        Guid id = Guid.NewGuid();
        var s1 = new SessionDescriptor(id, "local-shell", SessionProtocol.LocalShell);
        var s2 = new SessionDescriptor(id, "local-shell", SessionProtocol.LocalShell);

        Assert.Null(s1.Host);
        Assert.Null(s1.Port);
        Assert.Equal(s1, s2);
    }

    [Fact]
    public void Win32DwmInterop_Handles_Invalid_Handles_And_Disabled_Mode_Safely()
    {
        Assert.Equal(20, Win32DwmInterop.DwmwaUseImmersiveDarkMode);
        Assert.False(Win32DwmInterop.TryApplyDarkTitleBar(nint.Zero, enabled: false));
        Assert.False(Win32DwmInterop.TryApplyDarkTitleBar(new nint(-1), enabled: true));
        Assert.False(Win32DwmInterop.TryApplyDarkTitleBar(new nint(0x7FFF_0001), enabled: false));
    }
}
