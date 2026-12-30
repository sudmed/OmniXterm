using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using OmniXterm.Core;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class HeadlessUiTests
{
    [AvaloniaFact]
    public void MainWindow_Opens_Cleanly_In_Headless_Mode_With_Dark_Defaults()
    {
        var viewModel = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = viewModel,
        };

        window.Show();

        Assert.Equal(AppMetadata.ProductName, window.Title);
        Assert.True(viewModel.IsDarkTitleBarEnabled);
        Assert.Equal("Ready", viewModel.StatusText);
        Assert.Equal(ThemeVariant.Dark, Avalonia.Application.Current?.RequestedThemeVariant);

        window.Close();
    }
}
