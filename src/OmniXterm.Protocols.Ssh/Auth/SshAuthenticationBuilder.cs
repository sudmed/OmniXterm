using System.Security.Cryptography;
using OmniXterm.Contracts.Protocols;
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
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(interactivePrompt);

        var methods = new List<AuthenticationMethod>();
        var disposables = new List<IDisposable>();

        try
        {
            AddPrivateKeyMethod(options, methods, disposables);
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
        try
        {
            using var stream = new MemoryStream(keyCopy, writable: false);
            PrivateKeyFile keyFile = string.IsNullOrEmpty(options.PrivateKeyPassphrase)
                ? new PrivateKeyFile(stream)
                : new PrivateKeyFile(stream, options.PrivateKeyPassphrase);
            disposables.Add(keyFile);

            var method = new PrivateKeyAuthenticationMethod(options.Username, keyFile);
            disposables.Add(method);
            methods.Add(method);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyCopy);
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
