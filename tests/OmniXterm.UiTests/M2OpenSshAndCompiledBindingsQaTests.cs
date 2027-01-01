using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Headless.XUnit;
using OmniXterm.Contracts.Sessions;
using OmniXterm.UI.Composition;
using OmniXterm.UI.ViewModels;
using OmniXterm.UI.ViewModels.Sessions;
using OmniXterm.UI.Views;
using Xunit;
using static OmniXterm.UiTests.WorkspaceUiTestHelpers;

namespace OmniXterm.UiTests;

public sealed class M2OpenSshAndCompiledBindingsQaTests
{
    [AvaloniaFact]
    public async Task OpenSshConfigWatcher_LiveEdit_Reloads_ReadOnly_Folder_And_Preserves_Security_Invariants()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "OmniXterm.UiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "portable.marker"), string.Empty);
        string sshConfigPath = Path.Combine(tempDir, "ssh_config");
        await File.WriteAllTextAsync(sshConfigPath, """
            Match exec "calc.exe"
                User evil
            Host bastion-live
                HostName 192.0.2.50
                User ops
                Port 2222
            """);

        using var root = new AppCompositionRoot(new AppCompositionOptions
        {
            BaseDirectory = tempDir,
            RoamingAppDataDirectory = Path.Combine(tempDir, "roaming"),
            LocalAppDataDirectory = Path.Combine(tempDir, "local"),
            OpenSshConfigPath = sshConfigPath,
            EnableSystemLockMonitor = false,
            EnableOpenSshWatcher = true,
            InitializeScrollbackSecurity = false,
            AutoStartLocalShell = false,
            VaultArgon2MemoryKiB = 8_192,
            VaultArgon2Iterations = 1,
            VaultArgon2Parallelism = 1,
        });

        MainWindow window = root.CreateMainWindow();
        try
        {
            window.Show();
            FlushUi();
            await root.StartBackgroundServicesAsync();

            MainWindowViewModel vm = Assert.IsType<MainWindowViewModel>(window.DataContext);
            SessionTreeViewModel tree = Assert.IsType<SessionTreeViewModel>(vm.SessionTree);

            Assert.True(await WaitUntilAsync(() => tree.VisibleNodes.Any(n => n.DisplayName == "bastion-live")));
            SessionTreeNodeViewModel sshNode = Assert.Single(tree.VisibleNodes, n => n.DisplayName == "bastion-live");
            Assert.True(sshNode.IsReadOnly);
            Assert.False(sshNode.IsEditable);
            Assert.Contains(
                root.OpenSshConfigWatcher.Current.Warnings,
                w => w.Message.Contains("Match exec", StringComparison.OrdinalIgnoreCase));

            // Live edit ~/.ssh/config -> watcher debounces and updates SessionTreeViewModel
            await File.WriteAllTextAsync(sshConfigPath, """
                Host bastion-live
                    HostName 192.0.2.50
                    User ops
                    Port 2222
                Host app-reloaded
                    HostName 192.0.2.51
                    User deploy
                    Port 2200
                """);

            Assert.True(
                await WaitUntilAsync(() => tree.VisibleNodes.Any(n => n.DisplayName == "app-reloaded"), timeoutMs: 3_500),
                "Expected debounced OpenSSH watcher to reload newly added host into SessionTree.");

            // Duplicating a read-only OpenSSH session creates a writable persisted copy
            SessionTreeNodeViewModel reloadedNode = Assert.Single(tree.VisibleNodes, n => n.DisplayName == "app-reloaded");
            SessionDefinition copy = await tree.DuplicateSessionAsync(reloadedNode.Id);
            Assert.False(copy.IsReadOnly);
            Assert.Null(copy.FolderId);
            Assert.Equal("app-reloaded (Copy)", copy.Name);
        }
        finally
        {
            await CloseWindowAndWaitAsync(window);
            TryDeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void UiAxamlFiles_Enforce_CompiledBindings_And_DataType()
    {
        string repoRoot = LocateRepoRoot();
        string uiDir = Path.Combine(repoRoot, "src", "OmniXterm.UI");
        string viewsDir = Path.Combine(uiDir, "Views");
        string[] allAxamlFiles = Directory.GetFiles(uiDir, "*.axaml", SearchOption.AllDirectories);
        string[] viewAxamlFiles = Directory.GetFiles(viewsDir, "*.axaml", SearchOption.AllDirectories);

        Assert.NotEmpty(allAxamlFiles);
        Assert.True(viewAxamlFiles.Length >= 6, $"Expected at least 6 view AXAML files, found {viewAxamlFiles.Length}.");

        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (string file in allAxamlFiles)
        {
            string raw = File.ReadAllText(file);
            Assert.DoesNotContain("CompileBindings=\"False\"", raw, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string viewFile in viewAxamlFiles)
        {
            XDocument doc = XDocument.Load(viewFile);
            XElement rootElement = Assert.IsType<XElement>(doc.Root);
            Assert.False(
                string.IsNullOrWhiteSpace(rootElement.Attribute(xNs + "DataType")?.Value),
                $"Missing root x:DataType in {Path.GetRelativePath(repoRoot, viewFile)}.");

            foreach (XElement template in doc.Descendants().Where(static e => e.Name.LocalName == "DataTemplate"))
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(template.Attribute(xNs + "DataType")?.Value),
                    $"Missing DataTemplate x:DataType in {Path.GetRelativePath(repoRoot, viewFile)}.");
            }
        }
    }

    internal static string LocateRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OmniXterm.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OmniXterm.sln from test base directory.");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2_000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            FlushUi();
            if (predicate())
            {
                return true;
            }

            await Task.Delay(40);
        }

        FlushUi();
        return predicate();
    }
}
