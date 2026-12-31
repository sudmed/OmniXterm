using Avalonia;
using Avalonia.Media;

namespace OmniXterm.UI.Controls.Terminal;

public readonly record struct TerminalCellMetrics(
    double DpiScale,
    double FontSize,
    double CellWidth,
    double CellHeight,
    double BaselineOffset,
    double UnderlineOffset,
    double StrikethroughOffset,
    double StrokeThickness)
{
    public const double MinDpiScale = 0.25;
    public const double MinFontSize = 6.0;
    public const double MaxFontSize = 72.0;

    public int PhysicalCellWidthPx => (int)Math.Round(CellWidth * DpiScale, MidpointRounding.AwayFromZero);

    public int PhysicalCellHeightPx => (int)Math.Round(CellHeight * DpiScale, MidpointRounding.AwayFromZero);

    public static TerminalCellMetrics Measure(Typeface typeface, double fontSize, double dpiScale)
    {
        double clampedScale = ClampDpiScale(dpiScale);
        double clampedFontSize = Math.Clamp(fontSize, MinFontSize, MaxFontSize);

        if (FontManager.Current.TryGetGlyphTypeface(typeface, out IGlyphTypeface? glyphTypeface) &&
            glyphTypeface is not null &&
            glyphTypeface.Metrics.DesignEmHeight > 0)
        {
            return MeasureFromGlyphTypeface(glyphTypeface, clampedFontSize, clampedScale);
        }

        double fallbackWidth = clampedFontSize * 0.6;
        double fallbackHeight = clampedFontSize * 1.25;
        double fallbackBaseline = clampedFontSize * 0.95;
        return CreateFromRaw(fallbackWidth, fallbackHeight, fallbackBaseline, clampedFontSize, clampedScale);
    }

    public static TerminalCellMetrics CreateFromRaw(
        double rawCellWidth,
        double rawCellHeight,
        double rawBaseline,
        double fontSize,
        double dpiScale)
    {
        double scale = ClampDpiScale(dpiScale);
        double safeFontSize = Math.Clamp(fontSize, MinFontSize, MaxFontSize);
        double safeRawWidth = Math.Max(1.0, rawCellWidth);
        double safeRawHeight = Math.Max(1.0, rawCellHeight);

        double cellWidth = SnapCeilingToPhysicalPixel(safeRawWidth, scale);
        double cellHeight = SnapCeilingToPhysicalPixel(safeRawHeight, scale);
        double baseline = Math.Clamp(SnapToPhysicalPixel(rawBaseline, scale), 1.0 / scale, cellHeight - (1.0 / scale));
        double stroke = Math.Max(1.0 / scale, SnapToPhysicalPixel(safeFontSize / 14.0, scale));
        double underline = Math.Min(cellHeight - stroke, SnapToPhysicalPixel(baseline + Math.Max(1.0, stroke * 1.5), scale));
        double strikethrough = SnapToPhysicalPixel(baseline * 0.62, scale);

        return new TerminalCellMetrics(
            scale,
            safeFontSize,
            cellWidth,
            cellHeight,
            baseline,
            underline,
            strikethrough,
            stroke);
    }

    public static double ClampDpiScale(double dpiScale)
    {
        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale < MinDpiScale)
        {
            return 1.0;
        }

        return dpiScale;
    }

    public static double SnapToPhysicalPixel(double dip, double dpiScale)
    {
        double scale = ClampDpiScale(dpiScale);
        return Math.Round(dip * scale, MidpointRounding.AwayFromZero) / scale;
    }

    public static double SnapCeilingToPhysicalPixel(double dip, double dpiScale)
    {
        double scale = ClampDpiScale(dpiScale);
        double scaled = dip * scale;
        double ceiling = Math.Ceiling(scaled - 1e-6);
        return Math.Max(1.0, ceiling) / scale;
    }

    public Point GetCellOrigin(int column, int row)
    {
        double x = SnapToPhysicalPixel(column * CellWidth, DpiScale);
        double y = SnapToPhysicalPixel(row * CellHeight, DpiScale);
        return new Point(x, y);
    }

    public Rect GetCellRect(int column, int row, int columnSpan = 1)
    {
        double x0 = SnapToPhysicalPixel(column * CellWidth, DpiScale);
        double x1 = SnapToPhysicalPixel((column + Math.Max(1, columnSpan)) * CellWidth, DpiScale);
        double y0 = SnapToPhysicalPixel(row * CellHeight, DpiScale);
        double y1 = SnapToPhysicalPixel((row + 1) * CellHeight, DpiScale);
        return new Rect(x0, y0, Math.Max(0.0, x1 - x0), Math.Max(0.0, y1 - y0));
    }

    public (int Column, int Row) HitTestCell(Point point, int maxColumns, int maxRows)
    {
        int col = CellWidth > 0 ? (int)Math.Floor(point.X / CellWidth) : 0;
        int row = CellHeight > 0 ? (int)Math.Floor(point.Y / CellHeight) : 0;
        int clampedCol = Math.Clamp(col, 0, Math.Max(0, maxColumns - 1));
        int clampedRow = Math.Clamp(row, 0, Math.Max(0, maxRows - 1));
        return (clampedCol, clampedRow);
    }

    public (int Columns, int Rows) CalculateGridSize(Size viewportSize)
    {
        if (viewportSize.Width <= 0 || viewportSize.Height <= 0 || CellWidth <= 0 || CellHeight <= 0)
        {
            return (1, 1);
        }

        int columns = Math.Max(1, (int)Math.Floor((viewportSize.Width * DpiScale + 1e-6) / PhysicalCellWidthPx));
        int rows = Math.Max(1, (int)Math.Floor((viewportSize.Height * DpiScale + 1e-6) / PhysicalCellHeightPx));
        return (columns, rows);
    }

    private static TerminalCellMetrics MeasureFromGlyphTypeface(
        IGlyphTypeface glyphTypeface,
        double fontSize,
        double dpiScale)
    {
        FontMetrics fm = glyphTypeface.Metrics;
        double emScale = fontSize / fm.DesignEmHeight;

        double rawWidth = MeasureRepresentativeAdvance(glyphTypeface, emScale, fontSize);
        double ascent = Math.Abs(fm.Ascent) * emScale;
        double descent = Math.Abs(fm.Descent) * emScale;
        double lineGap = Math.Max(0.0, fm.LineGap * emScale);
        double rawHeight = Math.Max(fontSize, ascent + descent + lineGap);
        double rawBaseline = ascent + (lineGap * 0.5);

        return CreateFromRaw(rawWidth, rawHeight, rawBaseline, fontSize, dpiScale);
    }

    private static double MeasureRepresentativeAdvance(IGlyphTypeface glyphTypeface, double emScale, double fontSize)
    {
        ReadOnlySpan<uint> sampleChars = ['M', 'W', '0', 'x'];
        double maxAdvance = 0.0;

        for (int i = 0; i < sampleChars.Length; i++)
        {
            if (glyphTypeface.TryGetGlyph(sampleChars[i], out ushort glyphIndex))
            {
                double advance = glyphTypeface.GetGlyphAdvance(glyphIndex) * emScale;
                if (advance > maxAdvance)
                {
                    maxAdvance = advance;
                }
            }
        }

        return maxAdvance > 0.0 ? maxAdvance : fontSize * 0.6;
    }
}
