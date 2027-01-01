using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.Core.Security;

public sealed class VaultService : IVaultService
{
    private readonly VaultOptions _options;
    private readonly IDataProtector _dataProtector;
    private readonly IPlatformUnlockProvider _platformUnlockProvider;
    private readonly ISystemLockMonitor _systemLockMonitor;
    private readonly bool _ownsSystemLockMonitor;
    private readonly ITimer _idleTimer;
    private readonly VaultQuickUnlockStore _quickUnlockStore;
    private readonly VaultState _state = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public VaultService(
        VaultOptions options,
        IDataProtector? dataProtector = null,
        IPlatformUnlockProvider? platformUnlockProvider = null,
        ISystemLockMonitor? systemLockMonitor = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.VaultFilePath))
        {
            throw new ArgumentException("Vault file path cannot be empty.", nameof(options));
        }

        _options = options;
        _dataProtector = dataProtector ?? new WindowsDataProtector();
        _platformUnlockProvider = platformUnlockProvider ?? new WindowsHelloUnlockProvider();
        _ownsSystemLockMonitor = systemLockMonitor is null;
        _systemLockMonitor = systemLockMonitor ?? new WindowsSystemLockMonitor();
        _quickUnlockStore = new VaultQuickUnlockStore(options, _dataProtector);
        _idleTimer = (timeProvider ?? TimeProvider.System)
            .CreateTimer(OnIdleTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _systemLockMonitor.SystemLocked += OnSystemLocked;
    }

    public string Scheme => CredentialSchemes.Vault;
    public bool Exists => File.Exists(_options.VaultFilePath);
    public bool IsUnlocked => _state.IsUnlocked;
    public bool IsQuickUnlockEnabled => _quickUnlockStore.Exists;
    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public event Action<bool>? LockStateChanged;

    public async Task CreateAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (masterPassword.IsEmpty)
            throw new ArgumentException("Master password cannot be empty.", nameof(masterPassword));

        VaultCryptoOperations.ValidateKdfOptions(_options);
        var stateChanged = await RunLockedAsync(async () =>
        {
            var changed = await VaultWorkflows.CreateLockedAsync(_options, _state, masterPassword, ct).ConfigureAwait(false);
            ResetIdleTimer();
            return changed;
        }, ct).ConfigureAwait(false);

        if (stateChanged)
            LockStateChanged?.Invoke(true);
    }

    public async Task<bool> UnlockAsync(ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!Exists)
            throw new FileNotFoundException("Vault file does not exist.", _options.VaultFilePath);

        var (unlocked, stateChanged) = await RunLockedAsync(async () =>
        {
            var result = await VaultWorkflows.UnlockLockedAsync(_options, _state, masterPassword, ct).ConfigureAwait(false);
            if (result.Unlocked) ResetIdleTimer();
            else StopIdleTimer();
            return result;
        }, ct).ConfigureAwait(false);

        if (stateChanged)
            LockStateChanged?.Invoke(unlocked);

        return unlocked;
    }

    public async Task<bool> TryQuickUnlockAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!_dataProtector.IsSupported || !Exists || !_quickUnlockStore.Exists)
            return false;

        var unlocked = await RunLockedAsync(async () =>
        {
            var ok = await VaultWorkflows.TryQuickUnlockLockedAsync(
                _options, _state, _quickUnlockStore, _platformUnlockProvider, ct).ConfigureAwait(false);
            if (ok) ResetIdleTimer();
            return ok;
        }, ct).ConfigureAwait(false);

        if (unlocked)
            LockStateChanged?.Invoke(true);

        return unlocked;
    }

    public async Task EnableQuickUnlockAsync(bool requireUserVerification = false, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!_dataProtector.IsSupported)
            throw new PlatformNotSupportedException("Quick unlock is not supported on this platform.");

        if (requireUserVerification && !await _platformUnlockProvider.IsAvailableAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Platform user verification is not available.");

        await RunUnlockedAsync(async () =>
        {
            await _quickUnlockStore.SaveAsync(_state.MasterKey, _state.CurrentSalt, requireUserVerification, ct)
                .ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    public Task DisableQuickUnlockAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return RunLockedAsync(async () =>
        {
            await _quickUnlockStore.DeleteAsync(ct).ConfigureAwait(false);
            return 0;
        }, ct);
    }

    public async Task RotateMasterPasswordAsync(
        ReadOnlyMemory<char> currentPassword,
        ReadOnlyMemory<char> newPassword,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (newPassword.IsEmpty)
            throw new ArgumentException("New master password cannot be empty.", nameof(newPassword));
        if (!Exists)
            throw new FileNotFoundException("Vault file does not exist.", _options.VaultFilePath);

        VaultCryptoOperations.ValidateKdfOptions(_options);
        var stateChanged = await RunLockedAsync(async () =>
        {
            var changed = await VaultWorkflows.RotateMasterPasswordLockedAsync(
                _options, _state, _quickUnlockStore, _dataProtector, currentPassword, newPassword, ct)
                .ConfigureAwait(false);
            ResetIdleTimer();
            return changed;
        }, ct).ConfigureAwait(false);

        if (stateChanged)
            LockStateChanged?.Invoke(true);
    }

    public Task<SecretEntry?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (string.IsNullOrWhiteSpace(key))
        {
            return Task.FromResult<SecretEntry?>(null);
        }

        return RunUnlockedAsync(() => Task.FromResult(_state.GetSecretCopy(key)), ct);
    }

    public async Task SetSecretAsync(
        string id,
        string name,
        SecretKind kind,
        string? username,
        ReadOnlyMemory<byte> secretBytes,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var copy = secretBytes.ToArray();
        try
        {
            await RunUnlockedAsync(async () =>
            {
                _state.SetEntry(id, name, kind, username, copy);
                copy = null;
                await VaultCryptoOperations.SaveVaultAsync(
                    _state.CurrentSalt, _state.MasterKey, _options, _state.Entries, ct).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            if (copy is not null)
            {
                CryptographicOperations.ZeroMemory(copy);
            }
        }
    }

    public Task DeleteSecretAsync(string id, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RunUnlockedAsync(async () =>
        {
            if (_state.DeleteEntry(id))
            {
                await VaultCryptoOperations.SaveVaultAsync(
                    _state.CurrentSalt, _state.MasterKey, _options, _state.Entries, ct).ConfigureAwait(false);
            }

            return 0;
        }, ct);
    }

    public Task<IReadOnlyList<SecretMetadata>> ListSecretsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return RunUnlockedAsync(() => Task.FromResult(_state.ListMetadata()), ct);
    }

    public void NotifyUserActivity()
    {
        if (IsDisposed || !_state.IsUnlocked)
            return;

        try
        {
            ResetIdleTimer();
        }
        catch (ObjectDisposedException) when (IsDisposed)
        {
            return;
        }
    }

    public void Lock()
    {
        if (IsDisposed)
            return;

        bool changed;
        _gate.Wait();
        try
        {
            if (IsDisposed)
                return;

            changed = _state.Clear();
            StopIdleTimer();
        }
        finally
        {
            _gate.Release();
        }

        if (changed)
            LockStateChanged?.Invoke(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _systemLockMonitor.SystemLocked -= OnSystemLocked;
        bool changed;
        _gate.Wait();
        try
        {
            changed = _state.Clear();
            StopIdleTimer();
            _idleTimer.Dispose();
        }
        finally
        {
            _gate.Release();
        }

        _gate.Dispose();
        if (_ownsSystemLockMonitor)
            _systemLockMonitor.Dispose();

        if (changed)
            LockStateChanged?.Invoke(false);
    }

    private async Task<T> RunLockedAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<T> RunUnlockedAsync<T>(Func<Task<T>> action, CancellationToken ct) =>
        RunLockedAsync(() =>
        {
            _state.EnsureUnlocked();
            ResetIdleTimer();
            return action();
        }, ct);

    private void OnIdleTimerElapsed(object? state) => SafeLockFromCallback();

    private void OnSystemLocked(SystemLockReason _) => SafeLockFromCallback();

    private void SafeLockFromCallback()
    {
        try
        {
            if (!IsDisposed)
                Lock();
        }
        catch (ObjectDisposedException) when (IsDisposed)
        {
            return;
        }
    }

    private void ResetIdleTimer() =>
        _idleTimer.Change(_options.EffectiveIdleLockTimeout, Timeout.InfiniteTimeSpan);

    private void StopIdleTimer() =>
        _idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
}
