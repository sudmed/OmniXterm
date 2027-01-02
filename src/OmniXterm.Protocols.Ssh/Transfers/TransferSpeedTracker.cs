namespace OmniXterm.Protocols.Ssh.Transfers;

internal sealed class TransferSpeedTracker
{
    private const double SmoothingAlpha = 0.30;
    private const double MinSampleSeconds = 0.05;

    private readonly TimeProvider _timeProvider;
    private long _lastTimestamp;
    private long _lastBytes;
    private double _smoothedBytesPerSecond;
    private bool _hasSample;

    public TransferSpeedTracker(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public double BytesPerSecond => _smoothedBytesPerSecond;

    public void Reset(long initialBytes)
    {
        _lastTimestamp = _timeProvider.GetTimestamp();
        _lastBytes = Math.Max(0, initialBytes);
        _smoothedBytesPerSecond = 0;
        _hasSample = false;
    }

    public (double BytesPerSecond, TimeSpan? EstimatedRemaining) Update(long currentBytes, long totalBytes)
    {
        long now = _timeProvider.GetTimestamp();
        double elapsedSeconds = _timeProvider.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
        long deltaBytes = Math.Max(0, currentBytes - _lastBytes);

        if (elapsedSeconds >= MinSampleSeconds && deltaBytes > 0)
        {
            double instantRate = deltaBytes / elapsedSeconds;
            _smoothedBytesPerSecond = _hasSample
                ? (SmoothingAlpha * instantRate) + ((1.0 - SmoothingAlpha) * _smoothedBytesPerSecond)
                : instantRate;
            _hasSample = true;
            _lastTimestamp = now;
            _lastBytes = currentBytes;
        }

        TimeSpan? eta = ComputeEta(currentBytes, totalBytes, _smoothedBytesPerSecond);
        return (_smoothedBytesPerSecond, eta);
    }

    public static TimeSpan? ComputeEta(long transferredBytes, long totalBytes, double bytesPerSecond)
    {
        if (totalBytes <= 0 || transferredBytes >= totalBytes)
        {
            return totalBytes > 0 ? TimeSpan.Zero : null;
        }

        if (bytesPerSecond <= 0.001 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond))
        {
            return null;
        }

        double remainingSeconds = (totalBytes - transferredBytes) / bytesPerSecond;
        if (remainingSeconds > TimeSpan.MaxValue.TotalSeconds / 2)
        {
            return null;
        }

        return TimeSpan.FromSeconds(remainingSeconds);
    }
}
