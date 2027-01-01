using System.Security.Cryptography;
using OmniXterm.Contracts.Security;

namespace OmniXterm.UnitTests.Security;

internal sealed class StubDataProtector(bool isSupported) : IDataProtector
{
    public bool IsSupported { get; } = isSupported;

    public byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> entropy = default)
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException();
        }

        var result = new byte[plaintext.Length + 32];
        for (var i = 0; i < plaintext.Length; i++)
        {
            var mask = entropy.IsEmpty ? (byte)0x5A : entropy[i % entropy.Length];
            result[i] = (byte)(plaintext[i] ^ mask);
        }

        ComputeTag(entropy, plaintext, result.AsSpan(plaintext.Length, 32));
        return result;
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, ReadOnlySpan<byte> entropy = default)
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException();
        }

        if (protectedData.Length < 32)
        {
            throw new CryptographicException("Invalid protected blob.");
        }

        var payloadLen = protectedData.Length - 32;
        var plaintext = new byte[payloadLen];
        for (var i = 0; i < payloadLen; i++)
        {
            var mask = entropy.IsEmpty ? (byte)0x5A : entropy[i % entropy.Length];
            plaintext[i] = (byte)(protectedData[i] ^ mask);
        }

        Span<byte> expectedTag = stackalloc byte[32];
        ComputeTag(entropy, plaintext, expectedTag);
        if (!CryptographicOperations.FixedTimeEquals(expectedTag, protectedData[payloadLen..]))
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException("Protected data authentication failed.");
        }

        return plaintext;
    }

    private static void ComputeTag(ReadOnlySpan<byte> entropy, ReadOnlySpan<byte> plaintext, Span<byte> tag)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(entropy);
        sha.AppendData(plaintext);
        sha.GetHashAndReset(tag);
    }
}

internal sealed class StubUnlockProvider(
    bool isAvailable = false,
    Func<PlatformUnlockResult>? resultFactory = null) : IPlatformUnlockProvider
{
    public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(isAvailable);

    public Task<PlatformUnlockResult> RequestVerificationAsync(string message, CancellationToken ct = default) =>
        Task.FromResult(resultFactory?.Invoke() ?? PlatformUnlockResult.NotAvailable);
}

internal sealed class NoOpLockMonitor : ISystemLockMonitor
{
    public bool IsSupported => false;

    public event Action<SystemLockReason>? SystemLocked
    {
        add { }
        remove { }
    }

    public void Dispose()
    {
    }
}

internal sealed class TestSystemLockMonitor : ISystemLockMonitor
{
    public bool IsSupported => true;

    public event Action<SystemLockReason>? SystemLocked;

    public void RaiseLocked(SystemLockReason reason) => SystemLocked?.Invoke(reason);

    public void Dispose()
    {
    }
}

internal sealed class ControllableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly List<ControllableTimer> _timers = [];

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ControllableTimer(this, callback, state, dueTime);
        lock (_timers)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        _utcNow += delta;
        List<ControllableTimer> due;
        lock (_timers)
        {
            due = _timers.Where(t => t.IsArmed && t.FireAt <= _utcNow).ToList();
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    private sealed class ControllableTimer : ITimer
    {
        private readonly ControllableTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public ControllableTimer(
            ControllableTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            Change(dueTime, Timeout.InfiniteTimeSpan);
        }

        public bool IsArmed { get; private set; }
        public DateTimeOffset FireAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                IsArmed = false;
                return true;
            }

            FireAt = _owner._utcNow + dueTime;
            IsArmed = true;
            return true;
        }

        public void Fire()
        {
            IsArmed = false;
            _callback(_state);
        }

        public void Dispose() => IsArmed = false;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
