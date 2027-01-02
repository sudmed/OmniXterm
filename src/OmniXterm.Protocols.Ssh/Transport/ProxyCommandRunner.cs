using System.Diagnostics;
using System.Globalization;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Contracts.Sessions;

namespace OmniXterm.Protocols.Ssh.Transport;

internal sealed class ProxyCommandSession : IAsyncDisposable
{
    private const int MaxStderrDrainChars = 16_384;

    private readonly Process _process;
    private readonly SocketPairStreamBridge _bridge;
    private readonly CancellationTokenSource _stderrCts;
    private int _disposed;

    private ProxyCommandSession(
        Process process,
        SocketPairStreamBridge bridge,
        CancellationTokenSource stderrCts)
    {
        _process = process;
        _bridge = bridge;
        _stderrCts = stderrCts;
    }

    public System.Net.Sockets.Socket ClientSocket => _bridge.ClientSocket;

    public static async Task<ProxyCommandSession> StartAsync(
        string commandTemplate,
        string targetHost,
        int targetPort,
        string username,
        IProxyCommandTrustStore? trustStore,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? consentCallback,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandTemplate);
        await EnsureTrustedAsync(commandTemplate, targetHost, trustStore, consentCallback, ct).ConfigureAwait(false);

        ValidateTokenValue(targetHost, nameof(targetHost));
        ValidateTokenValue(username, nameof(username));

        ProcessStartInfo startInfo = BuildStartInfo(commandTemplate, targetHost, targetPort, username);
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to launch ProxyCommand '{startInfo.FileName}'.");
        }

        var stderrCts = new CancellationTokenSource();
        _ = DrainStandardErrorAsync(process.StandardError, stderrCts.Token);

        try
        {
            SocketPairStreamBridge bridge = await SocketPairStreamBridge
                .CreateAsync(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, disposeStreams: false, ct)
                .ConfigureAwait(false);
            return new ProxyCommandSession(process, bridge, stderrCts);
        }
        catch
        {
            await CancelAndDisposeStderrCtsAsync(stderrCts).ConfigureAwait(false);
            TryKillAndDispose(process);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await CancelAndDisposeStderrCtsAsync(_stderrCts).ConfigureAwait(false);
        await _bridge.DisposeAsync().ConfigureAwait(false);
        TryKillAndDispose(_process);
    }

    internal static ProcessStartInfo BuildStartInfo(
        string commandTemplate,
        string targetHost,
        int targetPort,
        string username)
    {
        // Split argv template BEFORE expanding %h/%p/%r per slot to prevent argument injection.
        (string rawFileName, List<string> rawArguments) = SplitCommandLine(commandTemplate);
        string fileName = ExpandTokens(rawFileName, targetHost, targetPort, username);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new InvalidOperationException("ProxyCommand executable could not be parsed.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string rawArg in rawArguments)
        {
            startInfo.ArgumentList.Add(ExpandTokens(rawArg, targetHost, targetPort, username));
        }

        return startInfo;
    }

    internal static string ExpandTokens(string template, string host, int port, string user)
    {
        var sb = new StringBuilder(template.Length + 32);
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '%' && i + 1 < template.Length)
            {
                char token = template[++i];
                switch (token)
                {
                    case '%':
                        sb.Append('%');
                        break;
                    case 'h':
                        sb.Append(host);
                        break;
                    case 'p':
                        sb.Append(port.ToString(CultureInfo.InvariantCulture));
                        break;
                    case 'r':
                        sb.Append(user);
                        break;
                    default:
                        sb.Append('%').Append(token);
                        break;
                }
            }
            else
            {
                sb.Append(template[i]);
            }
        }

        return sb.ToString();
    }

    internal static (string FileName, List<string> Arguments) SplitCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        char quoteChar = '\0';

        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (inQuotes)
            {
                if (c == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = c;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens.Count == 0
            ? (string.Empty, [])
            : (tokens[0], tokens.Skip(1).ToList());
    }

    internal static void ValidateTokenValue(string value, string paramName)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException($"ProxyCommand token '{paramName}' cannot be empty.", paramName);
        }

        if (value[0] == '-')
        {
            throw new ArgumentException($"ProxyCommand token '{paramName}' cannot begin with '-'.", paramName);
        }

        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c)
                || char.IsControl(c)
                || c is '"' or '\'' or ';' or '&' or '|' or '`' or '$' or '<' or '>')
            {
                throw new ArgumentException($"Unsafe character detected in ProxyCommand token '{paramName}'.", paramName);
            }
        }
    }

    private static async Task EnsureTrustedAsync(
        string commandTemplate,
        string targetHost,
        IProxyCommandTrustStore? trustStore,
        Func<SshProxyCommandConsentChallenge, Task<bool>>? consentCallback,
        CancellationToken ct)
    {
        if (trustStore is null)
        {
            throw new UnauthorizedAccessException(
                "ProxyCommand execution is blocked because no local-trust store is configured.");
        }

        if (await trustStore.IsTrustedAsync(commandTemplate, ct).ConfigureAwait(false))
        {
            return;
        }

        string hash = trustStore.ComputeCommandHash(commandTemplate);
        if (consentCallback is null)
        {
            throw new UnauthorizedAccessException(
                $"ProxyCommand (SHA-256: {hash}) is not trusted in local-trust.json.");
        }

        var challenge = new SshProxyCommandConsentChallenge(commandTemplate, hash, targetHost);
        bool approved = await consentCallback(challenge).ConfigureAwait(false);
        if (!approved)
        {
            throw new UnauthorizedAccessException(
                $"User declined ProxyCommand execution (SHA-256: {hash}).");
        }

        await trustStore.TrustAsync(commandTemplate, targetHost, ct).ConfigureAwait(false);
    }

    private static async Task DrainStandardErrorAsync(StreamReader stderr, CancellationToken ct)
    {
        char[] buffer = new char[512];
        int logged = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await stderr.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (logged < MaxStderrDrainChars)
                {
                    logged += read;
                    Debug.WriteLine($"[ProxyCommand stderr] {new string(buffer, 0, read)}");
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
        {
            Debug.WriteLine($"ProxyCommand stderr drain ended: {ex.Message}");
        }
    }

    private static async Task CancelAndDisposeStderrCtsAsync(CancellationTokenSource cts)
    {
        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            Debug.WriteLine($"ProxyCommand stderr CTS already disposed: {ex.Message}");
        }
        finally
        {
            cts.Dispose();
        }
    }

    private static void TryKillAndDispose(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Debug.WriteLine($"Ignoring ProxyCommand kill error during teardown: {ex.Message}");
        }
        finally
        {
            process.Dispose();
        }
    }
}
