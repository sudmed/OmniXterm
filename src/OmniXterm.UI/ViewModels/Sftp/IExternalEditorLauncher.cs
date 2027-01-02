using System.Diagnostics;

namespace OmniXterm.UI.ViewModels.Sftp;

public interface IExternalEditorLauncher
{
    void Launch(string localFilePath, string? configuredEditorPath = null);
}

public sealed class ProcessExternalEditorLauncher : IExternalEditorLauncher
{
    private readonly string _allowedRootDirectory;

    public ProcessExternalEditorLauncher(string allowedRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(allowedRootDirectory);
        _allowedRootDirectory = Path.GetFullPath(allowedRootDirectory);
    }

    public void Launch(string localFilePath, string? configuredEditorPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localFilePath);
        string fullFilePath = ValidateContainedLocalFile(localFilePath);
        string editorExecutable = ResolveEditorExecutable(configuredEditorPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = editorExecutable,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(fullFilePath);

        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException($"Failed to launch external editor '{editorExecutable}'.");
        }
    }

    private string ValidateContainedLocalFile(string localFilePath)
    {
        string fullPath = Path.GetFullPath(localFilePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Temp file to edit does not exist.", fullPath);
        }

        string rootWithSep = _allowedRootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _allowedRootDirectory
            : _allowedRootDirectory + Path.DirectorySeparatorChar;
        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(rootWithSep, cmp))
        {
            throw new UnauthorizedAccessException(
                $"External editor target '{fullPath}' is outside the protected temp edit directory.");
        }

        VerifyNoReparsePointsUpToRoot(fullPath, cmp);
        return fullPath;
    }

    private void VerifyNoReparsePointsUpToRoot(string fullFilePath, StringComparison cmp)
    {
        string? current = fullFilePath;
        while (!string.IsNullOrEmpty(current))
        {
            FileAttributes attrs = File.GetAttributes(current);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException(
                    $"External editor target '{current}' traverses a symlink or reparse point.");
            }

            if (string.Equals(current, _allowedRootDirectory, cmp))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }
    }

    private static string ResolveEditorExecutable(string? configuredEditorPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredEditorPath))
        {
            string fullEditor = Path.GetFullPath(configuredEditorPath.Trim());
            if (!File.Exists(fullEditor))
            {
                throw new FileNotFoundException("Configured external editor executable was not found.", fullEditor);
            }

            return fullEditor;
        }

        if (OperatingSystem.IsWindows())
        {
            string notepadPath = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            if (!File.Exists(notepadPath))
            {
                throw new FileNotFoundException("Default system editor was not found.", notepadPath);
            }

            return notepadPath;
        }

        throw new InvalidOperationException("An explicit external editor path must be configured on this platform.");
    }
}
