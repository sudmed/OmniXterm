namespace OmniXterm.Protocols.Ssh.Reconnect;

public sealed class SshReconnectPolicy
{
    public static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromSeconds(30);

    public SshReconnectPolicy(
        TimeSpan? initialDelay = null,
        TimeSpan? maxDelay = null,
        int maxAttempts = 0)
    {
        InitialDelay = initialDelay is { Ticks: > 0 } init ? init : DefaultInitialDelay;
        MaxDelay = maxDelay is { Ticks: > 0 } max ? max : DefaultMaxDelay;
        MaxAttempts = Math.Max(0, maxAttempts);
    }

    public TimeSpan InitialDelay { get; }

    public TimeSpan MaxDelay { get; }

    /// <summary>0 means unlimited retries until manually canceled.</summary>
    public int MaxAttempts { get; }

    public TimeSpan ComputeDelay(int attemptNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attemptNumber, 1);
        int shift = Math.Min(attemptNumber - 1, 10);
        double multiplier = 1L << shift;
        double seconds = InitialDelay.TotalSeconds * multiplier;
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxDelay.TotalSeconds));
    }

    public bool ShouldRetry(int nextAttempt) => MaxAttempts == 0 || nextAttempt <= MaxAttempts;
}
