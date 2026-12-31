using Avalonia;
using Avalonia.Headless;
using OmniXterm.UI;

[assembly: AvaloniaTestApplication(typeof(OmniXterm.UiTests.UiTestAppBuilder))]

namespace OmniXterm.UiTests;

public static class UiTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            });
    }
}
