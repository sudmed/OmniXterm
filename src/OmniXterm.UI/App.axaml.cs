using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using OmniXterm.Protocols.Local.Security;
using OmniXterm.Terminal.Core.Scrollback;
using OmniXterm.UI.Composition;
using OmniXterm.UI.Platform;

namespace OmniXterm.UI;

public sealed class App : Application
{
    private AppCompositionRoot? _compositionRoot;

    public AppCompositionRoot? CompositionRoot => _compositionRoot;

    public PortableRuntimePaths RuntimePaths { get; private set; } = PortableRuntimePaths.Resolve();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Win32ModalChrome.EnsureGlobalDarkTitleBarHook();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        RuntimePaths = PortableRuntimePaths.Resolve();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _compositionRoot = new AppCompositionRoot();
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.Exit += OnDesktopExit;
            desktop.MainWindow = _compositionRoot.CreateMainWindow();
        }
        else
        {
            RuntimePaths.EnsureDataDirectoryCreated();
            InitializeScrollbackSecurity(RuntimePaths);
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

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        AppCompositionRoot? root = Interlocked.Exchange(ref _compositionRoot, null);
        root?.Dispose();
    }
}
