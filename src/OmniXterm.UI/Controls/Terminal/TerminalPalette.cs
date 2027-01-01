using Avalonia.Media;
using Avalonia.Media.Immutable;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed class TerminalPalette
{
    private const int MaxCachedBrushes = 512;

    private readonly Dictionary<uint, IBrush> _brushCache = new();

    public Color DefaultBackground { get; init; } = Color.FromRgb(0x1E, 0x1E, 0x1E);

    public Color DefaultForeground { get; init; } = Color.FromRgb(0xE6, 0xE6, 0xE6);

    public Color CursorColor { get; init; } = Color.FromRgb(0xF0, 0xF0, 0xF0);

    public Color CursorForegroundColor { get; init; } = Color.FromRgb(0x1E, 0x1E, 0x1E);

    public Color SelectionBackground { get; init; } = Color.FromRgb(0xE0, 0xE5, 0xEC);

    public Color SelectionForeground { get; init; } = Color.FromRgb(0x0E, 0x11, 0x16);

    public Color LightSelectionBackground { get; init; } = Color.FromRgb(0x1B, 0x24, 0x30);

    public Color LightSelectionForeground { get; init; } = Color.FromRgb(0xF8, 0xFA, 0xFC);

    public Color SelectionColor => IsDarkTheme ? SelectionBackground : LightSelectionBackground;

    public bool IsDarkTheme => ComputeRelativeLuminance(DefaultBackground) < 0.5;

    public Color SearchMatchColor { get; init; } = Color.FromArgb(0x70, 0xD1, 0x9A, 0x66);

    public Color ActiveSearchMatchColor { get; init; } = Color.FromArgb(0xB8, 0xE5, 0xC0, 0x7B);

    public Color HyperlinkColor { get; init; } = Color.FromRgb(0x4E, 0xA1, 0xFF);

    public IBrush GetBrush(Color color)
    {
        uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (_brushCache.TryGetValue(key, out IBrush? cached))
        {
            return cached;
        }

        if (_brushCache.Count >= MaxCachedBrushes)
        {
            _brushCache.Clear();
        }

        IBrush brush = new ImmutableSolidColorBrush(color);
        _brushCache[key] = brush;
        return brush;
    }

    public void ResolveCellColors(TerminalCell cell, out Color foreground, out Color background)
    {
        foreground = cell.ForegroundRgba == 0u ? DefaultForeground : ToAvaloniaColor(cell.ForegroundRgba);
        background = cell.BackgroundRgba == 0u ? DefaultBackground : ToAvaloniaColor(cell.BackgroundRgba);

        if ((cell.Attributes & CellAttributes.Inverse) != 0)
        {
            (foreground, background) = (background, foreground);
        }

        if ((cell.Attributes & CellAttributes.Dim) != 0)
        {
            foreground = BlendDim(foreground, background);
        }

        if ((cell.Attributes & CellAttributes.Hidden) != 0)
        {
            foreground = background;
        }
    }

    public void ResolveHighContrastCursorColors(
        Color cellBackground,
        out Color cursorFill,
        out Color cursorForeground)
    {
        double bgLuminance = ComputeRelativeLuminance(cellBackground);
        double defaultCursorLuminance = ComputeRelativeLuminance(CursorColor);
        if (Math.Abs(defaultCursorLuminance - bgLuminance) >= 0.35)
        {
            cursorFill = CursorColor;
            cursorForeground = defaultCursorLuminance >= 0.45 ? CursorForegroundColor : DefaultForeground;
            return;
        }

        if (bgLuminance >= 0.5)
        {
            cursorFill = CursorForegroundColor;
            cursorForeground = DefaultForeground;
        }
        else
        {
            cursorFill = CursorColor;
            cursorForeground = CursorForegroundColor;
        }
    }

    public void ResolveSelectionColors(out Color background, out Color foreground)
    {
        if (IsDarkTheme)
        {
            background = Color.FromArgb(0xFF, SelectionBackground.R, SelectionBackground.G, SelectionBackground.B);
            foreground = Color.FromArgb(0xFF, SelectionForeground.R, SelectionForeground.G, SelectionForeground.B);
        }
        else
        {
            background = Color.FromArgb(0xFF, LightSelectionBackground.R, LightSelectionBackground.G, LightSelectionBackground.B);
            foreground = Color.FromArgb(0xFF, LightSelectionForeground.R, LightSelectionForeground.G, LightSelectionForeground.B);
        }
    }

    public static Color ToAvaloniaColor(uint rgba)
    {
        TerminalColor color = TerminalColor.FromRgba(rgba);
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    public static double ComputeRelativeLuminance(Color color)
    {
        double r = LinearizeSrgbChannel(color.R / 255.0);
        double g = LinearizeSrgbChannel(color.G / 255.0);
        double b = LinearizeSrgbChannel(color.B / 255.0);
        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
    }

    public static double ComputeWcagContrastRatio(Color first, Color second)
    {
        double l1 = ComputeRelativeLuminance(first);
        double l2 = ComputeRelativeLuminance(second);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static Color BlendDim(Color foreground, Color background)
    {
        byte r = (byte)((foreground.R * 65 + background.R * 35) / 100);
        byte g = (byte)((foreground.G * 65 + background.G * 35) / 100);
        byte b = (byte)((foreground.B * 65 + background.B * 35) / 100);
        return Color.FromArgb(foreground.A, r, g, b);
    }

    private static double LinearizeSrgbChannel(double channel)
    {
        return channel <= 0.04045
            ? channel / 12.92
            : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }
}
