using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

public sealed class CliHookSecretProvider : ISecretProvider
{
    private const int MaxStdoutBytes = 1024 * 1024;
    private const int ReadChunkBytes = 4096;

    private static readonly HashSet<string> DisallowedShells = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "sh", "bash", "zsh", "fish",
        "dash", "ksh", "csh", "tcsh", "ash", "wscript", "cscript", "mshta",
    };

    private static readonly HashSet<string> DisallowedScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".com", ".ps1", ".vbs", ".vbe", ".js",
        ".jse", ".wsf", ".wsh", ".hta", ".sh", ".bash", ".zsh",
    };

    private readonly CliSecretProviderOptions _options;
    private readonly IPolicyService? _policyService;

    public CliHookSecretProvider(CliSecretProviderOptions options, IPolicyService? policyService = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _policyService = policyService;
    }

    public string Scheme => CredentialSchemes.Cli;

    public bool IsUnlocked =>
        _options.IsEnabled && !(_policyService?.Current.DisableExternalCliSecretProvider ?? false);

    public async Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!IsUnlocked)
        {
            throw new InvalidOperationException("External CLI secret provider is disabled.");
        }

        if (!TryResolveProfile(key, out var profile, out var secretKey, out var normalizedKey))
        {
            return null;
        }

        var startInfo = BuildStartInfo(profile, secretKey);
        return await ExecuteProcessAsync(profile, normalizedKey, startInfo, ct).ConfigureAwait(false);
    }

    internal ProcessStartInfo BuildStartInfo(CliSecretProfile profile, string secretKey)
    {
        ValidateExecutablePath(profile.ExecutablePath);
        ValidateNoControlChars(secretKey, nameof(secretKey));

        var startInfo = new ProcessStartInfo
        {
            FileName = profile.ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };

        foreach (var template in profile.ArgumentTemplates)
        {
            ValidateNoControlChars(template, nameof(profile.ArgumentTemplates));
            var arg = template
                .Replace("{key}", secretKey, StringComparison.Ordinal)
                .Replace("{secret}", secretKey, StringComparison.Ordinal);
            startInfo.ArgumentList.Add(arg);
        }

        if (profile.EnvironmentVariables is not null)
        {
            foreach (var kvp in profile.EnvironmentVariables)
            {
                ValidateNoControlChars(kvp.Key, nameof(profile.EnvironmentVariables));
                ValidateNoControlChars(kvp.Value, nameof(profile.EnvironmentVariables));
                startInfo.Environment[kvp.Key] = kvp.Value;
            }
        }

        return startInfo;
    }

    private bool TryResolveProfile(
        string rawKey,
        out CliSecretProfile profile,
        out string secretKey,
        out string normalizedKey)
    {
        var key = rawKey.Trim();
        if (key.StartsWith("//", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        ValidateNoControlChars(key, nameof(rawKey));
        normalizedKey = key;

        var exact = _options.Profiles.FirstOrDefault(p =>
            string.Equals(p.ProfileName, key, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            profile = exact;
            secretKey = string.Empty;
            return true;
        }

        var slashIndex = key.IndexOf('/');
        if (slashIndex > 0)
        {
            var profileName = key[..slashIndex];
            var found = _options.Profiles.FirstOrDefault(p =>
                string.Equals(p.ProfileName, profileName, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                profile = found;
                secretKey = key[(slashIndex + 1)..];
                return true;
            }
        }

        profile = null!;
        secretKey = string.Empty;
        return false;
    }

    private static async Task<SecretEntry?> ExecuteProcessAsync(
        CliSecretProfile profile,
        string normalizedKey,
        ProcessStartInfo startInfo,
        CancellationToken ct)
    {
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start CLI secret provider '{profile.ProfileName}'.");
        }

        process.StandardInput.Close();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(profile.EffectiveTimeout);
        using var abortCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        using var killReg = abortCts.Token.Register(static state => KillProcessTreeSafe((Process)state!), process);
        using var stdoutWriter = new ZeroingByteBufferWriter(256);

        await RunAndCaptureAsync(process, profile.ProfileName, stdoutWriter, ct, timeoutCts, abortCts)
            .ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"CLI secret provider '{profile.ProfileName}' exited with code {process.ExitCode}.");
        }

        var trimmed = TrimTrailingNewlines(stdoutWriter.WrittenSpan);
        if (trimmed.IsEmpty)
        {
            return null;
        }

        return new SecretEntry(normalizedKey, profile.ProfileName, SecretKind.Password, null, trimmed.ToArray());
    }

    private static async Task RunAndCaptureAsync(
        Process process,
        string profileName,
        ZeroingByteBufferWriter stdoutWriter,
        CancellationToken callerCt,
        CancellationTokenSource timeoutCts,
        CancellationTokenSource abortCts)
    {
        var stdoutTask = ReadBoundedStdoutAsync(process.StandardOutput.BaseStream, stdoutWriter, abortCts);
        var stderrTask = DrainStreamAsync(process.StandardError.BaseStream, abortCts.Token);
        var waitTask = process.WaitForExitAsync(abortCts.Token);

        try
        {
            await Task.WhenAll(waitTask, stdoutTask, stderrTask).ConfigureAwait(false);
        }
        catch
        {
            abortCts.Cancel();
            KillProcessTreeSafe(process);
            await ObserveTaskSafeAsync(stdoutTask).ConfigureAwait(false);
            await ObserveTaskSafeAsync(stderrTask).ConfigureAwait(false);
            await ObserveTaskSafeAsync(waitTask).ConfigureAwait(false);

            if (stdoutTask.IsFaulted && stdoutTask.Exception?.GetBaseException() is InvalidOperationException sizeEx)
            {
                ExceptionDispatchInfo.Capture(sizeEx).Throw();
            }

            if (callerCt.IsCancellationRequested)
            {
                throw new OperationCanceledException(callerCt);
            }

            if (timeoutCts.IsCancellationRequested)
            {
                throw new TimeoutException($"CLI secret provider '{profileName}' timed out.");
            }

            throw;
        }
    }

    private static async Task ReadBoundedStdoutAsync(
        Stream stream,
        ZeroingByteBufferWriter writer,
        CancellationTokenSource abortCts)
    {
        var buffer = new byte[ReadChunkBytes];
        var total = 0;
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, abortCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                total = checked(total + read);
                if (total > MaxStdoutBytes)
                {
                    abortCts.Cancel();
                    throw new InvalidOperationException("CLI secret provider output exceeded maximum allowed size.");
                }

                writer.Write(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static async Task ObserveTaskSafeAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Observed CLI helper task cleanup exception ({ex.GetType().Name}).");
        }
    }

    private static async Task DrainStreamAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[ReadChunkBytes];
        try
        {
            while (await stream.ReadAsync(buffer, ct).ConfigureAwait(false) > 0)
            {
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static ReadOnlySpan<byte> TrimTrailingNewlines(ReadOnlySpan<byte> data)
    {
        var len = data.Length;
        while (len > 0 && (data[len - 1] == (byte)'\n' || data[len - 1] == (byte)'\r'))
        {
            len--;
        }

        return data[..len];
    }

    private static void KillProcessTreeSafe(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            Debug.WriteLine($"CLI process tree kill skipped ({ex.GetType().Name}): {ex.HResult}");
        }
    }

    private static void ValidateExecutablePath(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("CLI secret provider executable path cannot be empty.");
        }

        ValidateNoControlChars(executablePath, nameof(executablePath));

        var trimmed = executablePath.Trim().TrimEnd('.');
        var extension = Path.GetExtension(trimmed);
        if (!string.IsNullOrEmpty(extension) && DisallowedScriptExtensions.Contains(extension))
        {
            throw new InvalidOperationException("Script files are not permitted as CLI secret providers.");
        }

        var fileNameNoExt = Path.GetFileNameWithoutExtension(trimmed);
        var fileName = Path.GetFileName(trimmed);
        if (DisallowedShells.Contains(fileNameNoExt) || DisallowedShells.Contains(fileName))
        {
            throw new InvalidOperationException("Shell interpreters are not permitted as CLI secret providers.");
        }
    }

    private static void ValidateNoControlChars(string value, string paramName)
    {
        if (value.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            throw new ArgumentException("Control characters are not permitted in CLI secret parameters.", paramName);
        }
    }
}
