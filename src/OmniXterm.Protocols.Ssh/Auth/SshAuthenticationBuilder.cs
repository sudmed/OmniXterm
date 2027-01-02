using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OmniXterm.Contracts.Protocols;
using OmniXterm.Protocols.Ssh.Agent;
using OmniXterm.Protocols.Ssh.Keys;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace OmniXterm.Protocols.Ssh.Auth;

internal sealed class SshAuthenticationBundle : IDisposable
{
    private readonly List<IDisposable> _disposables;

    public SshAuthenticationBundle(
        IReadOnlyList<AuthenticationMethod> methods,
        List<IDisposable> disposables)
    {
        Methods = methods;
        _disposables = disposables;
    }

    public IReadOnlyList<AuthenticationMethod> Methods { get; }

    public void Dispose()
    {
        foreach (IDisposable item in _disposables)
        {
            item.Dispose();
        }

        _disposables.Clear();
    }
}

internal static class SshAuthenticationBuilder
{
    public static SshAuthenticationBundle Build(
        SshConnectionOptions options,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        CancellationToken ct,
        ISshAgent? sshAgent = null,
        Func<SshAgentSignRequest, Task<bool>>? agentConfirmationCallback = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(interactivePrompt);

        var methods = new List<AuthenticationMethod>();
        var disposables = new List<IDisposable>();

        try
        {
            AddPrivateKeyMethod(options, methods, disposables);
            AddAgentMethod(options, sshAgent, agentConfirmationCallback, methods, disposables, ct);
            AddPasswordMethod(options, methods, disposables);
            AddKeyboardInteractiveMethod(options, interactivePrompt, methods, disposables, ct);

            if (methods.Count == 0)
            {
                var noneMethod = new NoneAuthenticationMethod(options.Username);
                methods.Add(noneMethod);
            }

            return new SshAuthenticationBundle(methods, disposables);
        }
        catch
        {
            foreach (IDisposable disposable in disposables)
            {
                disposable.Dispose();
            }

            throw;
        }
    }

    private static void AddAgentMethod(
        SshConnectionOptions options,
        ISshAgent? sshAgent,
        Func<SshAgentSignRequest, Task<bool>>? agentConfirmationCallback,
        List<AuthenticationMethod> methods,
        List<IDisposable> disposables,
        CancellationToken ct)
    {
        if (!options.UseAgent || sshAgent is not { IsAvailable: true })
        {
            return;
        }

        IReadOnlyList<SshAgentIdentity> identities;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            identities = sshAgent.ListIdentitiesAsync(timeoutCts.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Skipping SSH agent auth because listing identities failed: {ex.Message}");
            return;
        }

        if (identities.Count == 0)
        {
            return;
        }

        var agentSource = new SshAgentPrivateKeySource(
            identities,
            sshAgent,
            options.Host,
            options.AllowLegacyCrypto,
            agentConfirmationCallback,
            ct);
        var method = new PrivateKeyAuthenticationMethod(options.Username, agentSource);
        disposables.Add(method);
        methods.Add(method);
    }

    private static void AddPrivateKeyMethod(
        SshConnectionOptions options,
        List<AuthenticationMethod> methods,
        List<IDisposable> disposables)
    {
        if (options.PrivateKeyBytes is not { IsEmpty: false } keyMemory)
        {
            return;
        }

        byte[] keyCopy = keyMemory.ToArray();
        byte[]? convertedBytes = null;
        try
        {
            PrivateKeyFile keyFile;
            try
            {
                using var stream = new MemoryStream(keyCopy, writable: false);
                keyFile = string.IsNullOrEmpty(options.PrivateKeyPassphrase)
                    ? new PrivateKeyFile(stream)
                    : new PrivateKeyFile(stream, options.PrivateKeyPassphrase);
            }
            catch (Exception ex) when (ex is SshException or NotSupportedException or FormatException)
            {
                // Fallback through SshKeyService for PPK v2/v3 or PKCS#8 variants SSH.NET cannot read directly.
                ParsedSshPrivateKey parsed = SshKeyService.ParsePrivateKey(keyCopy, options.PrivateKeyPassphrase);
                string openSshText = OpenSshKeyCodec.Encode(parsed, passphrase: null);
                convertedBytes = Encoding.UTF8.GetBytes(openSshText);
                using var convertedStream = new MemoryStream(convertedBytes, writable: false);
                keyFile = new PrivateKeyFile(convertedStream);
            }

            disposables.Add(keyFile);

            var method = new PrivateKeyAuthenticationMethod(options.Username, keyFile);
            disposables.Add(method);
            methods.Add(method);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyCopy);
            if (convertedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(convertedBytes);
            }
        }
    }

    private static void AddPasswordMethod(
        SshConnectionOptions options,
        List<AuthenticationMethod> methods,
        List<IDisposable> disposables)
    {
        if (options.Password is null)
        {
            return;
        }

        var method = new PasswordAuthenticationMethod(options.Username, options.Password);
        disposables.Add(method);
        methods.Add(method);
    }

    private static void AddKeyboardInteractiveMethod(
        SshConnectionOptions options,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        List<AuthenticationMethod> methods,
        List<IDisposable> disposables,
        CancellationToken ct)
    {
        var method = new KeyboardInteractiveAuthenticationMethod(options.Username);
        disposables.Add(method);

        int passwordFallbackUsed = 0;
        method.AuthenticationPrompt += (_, args) =>
        {
            HandleKeyboardInteractivePrompts(
                options,
                args,
                interactivePrompt,
                ref passwordFallbackUsed,
                ct);
        };

        methods.Add(method);
    }

    private static void HandleKeyboardInteractivePrompts(
        SshConnectionOptions options,
        AuthenticationPromptEventArgs args,
        Func<string, string, bool, Task<string?>> interactivePrompt,
        ref int passwordFallbackUsed,
        CancellationToken ct)
    {
        if (args.Prompts.Count == 0)
        {
            return;
        }

        // Automatic password -> single echo-off keyboard-interactive fallback (once per connection attempt).
        if (args.Prompts.Count == 1
            && !args.Prompts[0].IsEchoed
            && options.Password is not null
            && Interlocked.CompareExchange(ref passwordFallbackUsed, 1, 0) == 0)
        {
            args.Prompts[0].Response = options.Password;
            return;
        }

        string title = string.IsNullOrWhiteSpace(args.Instruction)
            ? $"SSH Authentication ({options.Username}@{options.Host})"
            : args.Instruction;

        foreach (AuthenticationPrompt prompt in args.Prompts)
        {
            ct.ThrowIfCancellationRequested();
            string? answer = interactivePrompt(title, prompt.Request, prompt.IsEchoed)
                .GetAwaiter()
                .GetResult();

            if (answer is null)
            {
                throw new OperationCanceledException("SSH interactive authentication was cancelled by user.");
            }

            prompt.Response = answer;
        }
    }
}
