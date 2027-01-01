using OmniXterm.Contracts.Security;

namespace OmniXterm.Protocols.Local.Security;

public sealed class WindowsHelloUnlockProvider : IPlatformUnlockProvider
{
    private readonly Func<CancellationToken, Task<bool>>? _availabilityDelegate;
    private readonly Func<string, CancellationToken, Task<PlatformUnlockResult>>? _verificationDelegate;

    public WindowsHelloUnlockProvider()
    {
    }

    public WindowsHelloUnlockProvider(
        Func<CancellationToken, Task<bool>> availabilityDelegate,
        Func<string, CancellationToken, Task<PlatformUnlockResult>> verificationDelegate)
    {
        _availabilityDelegate = availabilityDelegate ?? throw new ArgumentNullException(nameof(availabilityDelegate));
        _verificationDelegate = verificationDelegate ?? throw new ArgumentNullException(nameof(verificationDelegate));
    }

    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || _availabilityDelegate is null)
        {
            return false;
        }

        return await _availabilityDelegate(ct).ConfigureAwait(false);
    }

    public async Task<PlatformUnlockResult> RequestVerificationAsync(string message, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || _verificationDelegate is null)
        {
            return PlatformUnlockResult.NotAvailable;
        }

        return await _verificationDelegate(message, ct).ConfigureAwait(false);
    }
}
