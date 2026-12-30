using System.Diagnostics;
using Xunit;

namespace OmniXterm.UnitTests;

public sealed class AntiStubScriptTests
{
    [Fact]
    public async Task AntiStubCheck_Passes_For_Clean_Code_And_Ignores_Bin_Obj()
    {
        string workspace = CreateIsolatedWorkspace();
        try
        {
            WriteWorkspaceFile(
                workspace,
                Path.Combine("src", "Sample", "Valid.cs"),
                """
                namespace Sample;
                public sealed class Valid
                {
                    public int Parse(string input)
                    {
                        try
                        {
                            return int.Parse(input);
                        }
                        catch (FormatException ex)
                        {
                            return ex.Message.Length;
                        }
                        catch (OverflowException)
                        {
                            /* handled */
                            return -1;
                        }
                    }
                }
                """);

            WriteWorkspaceFile(
                workspace,
                Path.Combine("src", "Sample", "obj", "Generated.cs"),
                "public class ObjStub { public void M() => throw new NotImplementedException(); }");
            WriteWorkspaceFile(
                workspace,
                Path.Combine("src", "Sample", "bin", "Generated.cs"),
                "public class BinStub { // TODO: ignored in bin\n }");

            (int exitCode, string output) = await RunAntiStubScriptAsync(workspace);

            Assert.Equal(0, exitCode);
            Assert.Contains("1 C# files scanned, 0 violations", output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public async Task AntiStubCheck_Passes_When_Src_Directory_Does_Not_Exist()
    {
        string workspace = CreateIsolatedWorkspace();
        try
        {
            (int exitCode, string output) = await RunAntiStubScriptAsync(workspace);

            Assert.Equal(0, exitCode);
            Assert.Contains("passed", output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Theory]
    [InlineData("[NotImplementedException]", "public class S { public void M() => throw new NotImplementedException(); }")]
    [InlineData("[TODO comment]", "public class S { // TODO: implement\n }")]
    [InlineData("[TODO comment]", "public class S { /* TODO implement */ }")]
    [InlineData("[FIXME comment]", "public class S { // FIXME: broken\n }")]
    [InlineData("[HACK comment]", "public class S { // HACK: workaround\n }")]
    [InlineData("[Empty catch block]", "public class S { public void M() { try { } catch { } } }")]
    [InlineData("[Empty catch block]", "public class S { public void M() { try { } catch (Exception) { // swallow\n } } }")]
    [InlineData("[Empty catch block]", "public class S { public void M() { try { } catch (Exception ex) when (ex != null) { /* ignore */ } } }")]
    public async Task AntiStubCheck_Blocks_Forbidden_Stub_Patterns(string expectedTag, string sourceCode)
    {
        string workspace = CreateIsolatedWorkspace();
        try
        {
            WriteWorkspaceFile(workspace, Path.Combine("src", "Sample", "Bad.cs"), sourceCode);

            (int exitCode, string output) = await RunAntiStubScriptAsync(workspace);

            Assert.Equal(1, exitCode);
            Assert.Contains(expectedTag, output, StringComparison.Ordinal);
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAntiStubScriptAsync(string workingDirectory)
    {
        string scriptPath = Path.Combine(SolutionPolicyTests.FindRepoRoot(), "scripts", "anti-stub-check.ps1");
        Assert.True(File.Exists(scriptPath), $"Script not found: {scriptPath}");

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start powershell process.");

        Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stdErrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync();
        string stdOut = await stdOutTask;
        string stdErr = await stdErrTask;

        return (process.ExitCode, stdOut + Environment.NewLine + stdErr);
    }

    private static string CreateIsolatedWorkspace()
    {
        string parent = Path.Combine(SolutionPolicyTests.FindRepoRoot(), "TestResults");
        string path = Path.Combine(parent, "anti-stub-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteWorkspaceFile(string workspaceRoot, string relativePath, string content)
    {
        string fullPath = Path.Combine(workspaceRoot, relativePath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(fullPath, content);
    }

    private static void DeleteWorkspace(string workspaceRoot)
    {
        if (Directory.Exists(workspaceRoot))
        {
            Directory.Delete(workspaceRoot, recursive: true);
        }

        string? parent = Path.GetDirectoryName(workspaceRoot);
        if (!string.IsNullOrEmpty(parent)
            && Directory.Exists(parent)
            && !Directory.EnumerateFileSystemEntries(parent).Any())
        {
            try
            {
                Directory.Delete(parent, recursive: false);
            }
            catch (IOException ex)
            {
                Debug.WriteLine(ex.Message);
            }
        }
    }
}
