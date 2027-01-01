using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Platform;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.Views;

namespace OmniXterm.UI;

public sealed class App : Application
{
    public PortableRuntimePaths RuntimePaths { get; private set; } = PortableRuntimePaths.Resolve();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        RuntimePaths = PortableRuntimePaths.Resolve();
        RuntimePaths.EnsureDataDirectoryCreated();
        InitializeScrollbackSecurity(RuntimePaths);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(RuntimePaths.IsPortableMode)
            {
                DataContext = new MainWindowViewModel(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    public static void InitializeScrollbackSecurity(PortableRuntimePaths runtimePaths)
    {
        ArgumentNullException.ThrowIfNull(runtimePaths);
        if (OperatingSystem.IsWindows())
        {
            ScrollbackSecurityDefaults.RegisterAclProtector(new WindowsUserOnlyAclProtector());
        }

        ScrollbackSecurityDefaults.SetDefaultSpillDirectory(runtimePaths.ScrollbackDirectory);
        _ = ScrollbackOrphanCleaner.CleanupOrphanFiles(runtimePaths.ScrollbackDirectory);
    }
}
