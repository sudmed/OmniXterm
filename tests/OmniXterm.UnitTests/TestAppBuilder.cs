using Avalonia;
using Avalonia.Headless;
using OmniXterm.UI;

[assembly: AvaloniaTestApplication(typeof(OmniXterm.UnitTests.TestAppBuilder))]

namespace OmniXterm.UnitTests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
