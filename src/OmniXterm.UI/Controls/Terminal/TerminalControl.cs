using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed partial class TerminalControl : Control
{
    private static readonly TimeSpan RedrawCoalesceInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan CursorBlinkInterval = TimeSpan.FromMilliseconds(530);

    private readonly TerminalPalette _palette = new();
    private readonly TerminalTextShaper _textShaper = new();
    private readonly TerminalSelectionModel _selection = new();
    private readonly DispatcherTimer _redrawTimer;
    private readonly DispatcherTimer _cursorBlinkTimer;

    private IScreenBuffer? _screenBuffer;
    private ITerminalHighlightEngine? _highlightEngine;
    private TerminalViewOptions _options = new();
    private ITerminalClipboard _clipboard;
    private IMultiLinePasteConfirmer? _multiLinePasteConfirmer;
    private TerminalCellMetrics _metrics;
    private double? _dpiScaleOverride;
    private long _scrollOffset;
    private IReadOnlyList<SearchMatch> _searchMatches = [];
    private int _activeSearchMatchIndex = -1;
    private bool _cursorBlinkVisible = true;
    private bool _redrawPending;
    private int _lastReportedColumns;
    private int _lastReportedRows;

    private TerminalCell[] _rowCellBuffer = new TerminalCell[256];
    private char[] _rowCharBuffer = new char[512];

    public TerminalControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        AutomationProperties.SetAutomationId(this, "TerminalControl");

        _clipboard = new AvaloniaTerminalClipboard(this);
        _multiLinePasteConfirmer = new WindowMultiLinePasteConfirmer(this);

        _redrawTimer = new DispatcherTimer { Interval = RedrawCoalesceInterval };
        _redrawTimer.Tick += OnRedrawTimerTick;

        _cursorBlinkTimer = new DispatcherTimer { Interval = CursorBlinkInterval };
        _cursorBlinkTimer.Tick += OnCursorBlinkTimerTick;

        _textShaper.ConfigureFont(_options.FontFamily);
        _metrics = TerminalCellMetrics.Measure(_textShaper.GetTypeface(CellAttributes.None), _options.FontSize, 1.0);
    }

    public IScreenBuffer? ScreenBuffer
    {
        get => _screenBuffer;
        set
        {
            _screenBuffer = value;
            _scrollOffset = 0;
            _selection.Clear();
            InvalidateVisual();
        }
    }

    public ITerminalHighlightEngine? HighlightEngine
    {
        get => _highlightEngine;
        set
        {
            _highlightEngine = value;
            InvalidateVisual();
        }
    }

    public TerminalViewOptions Options
    {
        get => _options;
        set
        {
            _options = value ?? new TerminalViewOptions();
            _textShaper.ConfigureFont(_options.FontFamily);
            UpdateMetrics();
            InvalidateVisual();
        }
    }

    public ITerminalClipboard Clipboard
    {
        get => _clipboard;
        set => _clipboard = value ?? new AvaloniaTerminalClipboard(this);
    }

    public IMultiLinePasteConfirmer? MultiLinePasteConfirmer
    {
        get => _multiLinePasteConfirmer;
        set => _multiLinePasteConfirmer = value;
    }

    public double? DpiScaleOverride
    {
        get => _dpiScaleOverride;
        set
        {
            _dpiScaleOverride = value;
            UpdateMetrics();
            InvalidateVisual();
        }
    }

    public TerminalCellMetrics Metrics => _metrics;

    public long ScrollOffset
    {
        get => _scrollOffset;
        set
        {
            long maxOffset = _screenBuffer?.ScrollbackLines ?? 0;
            long clamped = Math.Clamp(value, 0, maxOffset);
            if (_scrollOffset == clamped)
            {
                return;
            }

            _scrollOffset = clamped;
            ScrollOffsetChanged?.Invoke(_scrollOffset);
            InvalidateVisual();
        }
    }

    public TerminalSelection? CurrentSelection => _selection.CurrentSelection;

    public IReadOnlyList<SearchMatch> SearchMatches => _searchMatches;

    public int ActiveSearchMatchIndex => _activeSearchMatchIndex;

    public bool IsSearchActive { get; set; }

    public event Action<ReadOnlyMemory<byte>>? InputGenerated;

    public event Action<int, int>? GridSizeChanged;

    public event Action<long>? ScrollOffsetChanged;

    public event Action? SearchRequested;

    public event Action<bool>? SearchNavigationRequested;

    public void RequestRedraw()
    {
        if (!_redrawPending)
        {
            _redrawPending = true;
            if (!_redrawTimer.IsEnabled)
            {
                _redrawTimer.Start();
            }
        }
    }

    public void SetSearchResults(IReadOnlyList<SearchMatch> matches, int activeIndex)
    {
        _searchMatches = matches ?? [];
        _activeSearchMatchIndex = activeIndex;
        InvalidateVisual();
    }

    public void ClearSearchResults()
    {
        _searchMatches = [];
        _activeSearchMatchIndex = -1;
        InvalidateVisual();
    }

    public void ScrollToAbsoluteLine(long absoluteLine)
    {
        if (_screenBuffer is null || _screenBuffer.Rows <= 0)
        {
            return;
        }

        long totalLines = _screenBuffer.TotalLines;
        int rows = _screenBuffer.Rows;
        long targetLine = Math.Clamp(absoluteLine, 0, Math.Max(0, totalLines - 1));
        long desiredTop = Math.Clamp(targetLine - (rows / 2), 0, Math.Max(0, totalLines - rows));
        long maxTop = Math.Max(0, totalLines - rows);
        ScrollOffset = maxTop - desiredTop;
    }

    public void ScrollByLines(int deltaLines) => ScrollOffset += deltaLines;

    public void UpdateMetrics()
    {
        double scale = _dpiScaleOverride ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        Typeface regular = _textShaper.GetTypeface(CellAttributes.None);
        _metrics = TerminalCellMetrics.Measure(regular, _options.FontSize, scale);
        NotifyGridSizeIfChanged(Bounds.Size);
    }

    public void StopTimers()
    {
        _redrawTimer.Stop();
        _cursorBlinkTimer.Stop();
        _redrawPending = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateMetrics();
        if (IsBlinkCursorActive())
        {
            _cursorBlinkTimer.Start();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTimers();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size arranged = base.ArrangeOverride(finalSize);
        UpdateMetrics();
        NotifyGridSizeIfChanged(arranged);
        return arranged;
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        _cursorBlinkVisible = true;
        InvalidateVisual();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    private void OnRedrawTimerTick(object? sender, EventArgs e)
    {
        if (!_redrawPending)
        {
            _redrawTimer.Stop();
            return;
        }

        _redrawPending = false;
        ClampScrollOffset();
        InvalidateVisual();
    }

    private void OnCursorBlinkTimerTick(object? sender, EventArgs e)
    {
        if (!IsBlinkCursorActive())
        {
            _cursorBlinkVisible = true;
            return;
        }

        _cursorBlinkVisible = !_cursorBlinkVisible;
        InvalidateVisual();
    }

    private bool IsBlinkCursorActive()
    {
        CursorStyle style = ResolveCursorStyle();
        return style is CursorStyle.Default or CursorStyle.BlinkingBlock or CursorStyle.BlinkingUnderline or CursorStyle.BlinkingBar;
    }

    private CursorStyle ResolveCursorStyle()
    {
        CursorStyle bufferStyle = _screenBuffer?.CursorStyle ?? CursorStyle.Default;
        return bufferStyle == CursorStyle.Default ? _options.DefaultCursorStyle : bufferStyle;
    }

    private void ClampScrollOffset()
    {
        long maxOffset = _screenBuffer?.ScrollbackLines ?? 0;
        if (_scrollOffset > maxOffset)
        {
            _scrollOffset = maxOffset;
            ScrollOffsetChanged?.Invoke(_scrollOffset);
        }
    }

    private void NotifyGridSizeIfChanged(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        (int columns, int rows) = _metrics.CalculateGridSize(size);
        if (columns == _lastReportedColumns && rows == _lastReportedRows)
        {
            return;
        }

        _lastReportedColumns = columns;
        _lastReportedRows = rows;
        GridSizeChanged?.Invoke(columns, rows);
    }

    private long GetTopVisibleAbsoluteLine()
    {
        if (_screenBuffer is null)
        {
            return 0;
        }

        long maxTop = Math.Max(0, _screenBuffer.TotalLines - _screenBuffer.Rows);
        return Math.Clamp(maxTop - _scrollOffset, 0, maxTop);
    }
}
