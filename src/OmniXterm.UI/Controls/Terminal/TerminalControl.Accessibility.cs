using System.Text;
using Avalonia.Automation.Peers;
using Avalonia.Threading;
using OmniXterm.Contracts.Security;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl
{
    private static readonly TimeSpan DefaultSynchronizedOutputTimeout = TimeSpan.FromMilliseconds(250);

    private DispatcherTimer? _syncOutputSafetyTimer;
    private bool _syncOutputSafetyExpired;
    private TimeSpan _synchronizedOutputTimeout = DefaultSynchronizedOutputTimeout;

    public ISecretRedactor? SecretRedactor { get; set; }

    public string AccessibleName { get; set; } = "Terminal";

    public TimeSpan SynchronizedOutputTimeout
    {
        get => _synchronizedOutputTimeout;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _synchronizedOutputTimeout = value;
            if (_syncOutputSafetyTimer is not null)
            {
                _syncOutputSafetyTimer.Interval = value;
            }
        }
    }

    public bool IsSynchronizedOutputDeferred => IsSynchronizedOutputActive() && !_syncOutputSafetyExpired;

    public string GetAccessibleViewportText()
    {
        IScreenBuffer? buffer = _screenBuffer;
        if (buffer is null || buffer.Columns <= 0 || buffer.Rows <= 0 || buffer.TotalLines <= 0)
        {
            return string.Empty;
        }

        long topLine = GetTopVisibleAbsoluteLine();
        int rowCount = (int)Math.Min(buffer.Rows, buffer.TotalLines - topLine);
        var lines = new List<string>(rowCount);
        var rowBuilder = new StringBuilder(buffer.Columns);

        for (int r = 0; r < rowCount; r++)
        {
            ReadOnlySpan<TerminalCell> cells = buffer.GetLineSpan(topLine + r);
            rowBuilder.Clear();
            AppendAccessibleRowText(rowBuilder, cells);
            lines.Add(rowBuilder.ToString().TrimEnd(' '));
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        string text = string.Join('\n', lines);
        return SecretRedactor is not null ? SecretRedactor.Redact(text) : text;
    }

    public void SubmitAccessibleTextInput(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        byte[] encoded = TerminalKeyEncoder.EncodeText(text);
        if (encoded.Length == 0)
        {
            return;
        }

        ScrollOffset = 0;
        ResetCursorVisibilityOnInput();
        EmitInput(encoded);
    }

    public void NotifySynchronizedOutputChanged(bool enabled)
    {
        if (enabled)
        {
            _syncOutputSafetyExpired = false;
            EnsureSyncOutputSafetyTimerStarted();
            return;
        }

        _syncOutputSafetyExpired = false;
        StopSyncOutputSafetyTimer();
        if (_redrawPending)
        {
            FlushPendingRedrawNow();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new TerminalControlAutomationPeer(this);

    private bool IsSynchronizedOutputActive() =>
        _screenBuffer is not null &&
        (_screenBuffer.ActiveModes & TerminalModeFlags.SynchronizedOutput) != 0;

    private void EnsureSyncOutputSafetyTimerStarted()
    {
        if (_syncOutputSafetyTimer is null)
        {
            _syncOutputSafetyTimer = new DispatcherTimer { Interval = _synchronizedOutputTimeout };
            _syncOutputSafetyTimer.Tick += OnSyncOutputSafetyTimerTick;
        }

        if (!_syncOutputSafetyTimer.IsEnabled)
        {
            _syncOutputSafetyTimer.Start();
        }
    }

    private void StopSyncOutputSafetyTimer()
    {
        _syncOutputSafetyTimer?.Stop();
    }

    private void OnSyncOutputSafetyTimerTick(object? sender, EventArgs e)
    {
        _syncOutputSafetyExpired = true;
        StopSyncOutputSafetyTimer();
        if (_redrawPending)
        {
            FlushPendingRedrawNow();
        }
    }

    private void FlushPendingRedrawNow()
    {
        _redrawTimer.Stop();
        _redrawPending = false;
        ClampScrollOffset();
        TrackBufferCursorState(_screenBuffer);
        SyncCursorBlinkTimer();
        InvalidateVisual();
    }

    private static void AppendAccessibleRowText(StringBuilder sb, ReadOnlySpan<TerminalCell> cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            TerminalCell cell = cells[i];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            if (cell.Rune <= 0)
            {
                sb.Append(' ');
            }
            else if (cell.Rune <= 0xFFFF && !char.IsSurrogate((char)cell.Rune))
            {
                sb.Append((char)cell.Rune);
            }
            else if (Rune.TryCreate(cell.Rune, out Rune scalar))
            {
                sb.Append(scalar.ToString());
            }
            else
            {
                sb.Append('\uFFFD');
            }
        }
    }
}
