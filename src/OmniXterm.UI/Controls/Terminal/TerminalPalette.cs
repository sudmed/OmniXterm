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

    public Color SelectionColor { get; init; } = Color.FromArgb(0x78, 0x26, 0x4F, 0x78);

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

    public static Color ToAvaloniaColor(uint rgba)
    {
        TerminalColor color = TerminalColor.FromRgba(rgba);
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    private static Color BlendDim(Color foreground, Color background)
    {
        byte r = (byte)((foreground.R * 65 + background.R * 35) / 100);
        byte g = (byte)((foreground.G * 65 + background.G * 35) / 100);
        byte b = (byte)((foreground.B * 65 + background.B * 35) / 100);
        return Color.FromArgb(foreground.A, r, g, b);
    }

    private static double ComputeRelativeLuminance(Color color)
    {
        return ((0.2126 * color.R) + (0.7152 * color.G) + (0.0722 * color.B)) / 255.0;
    }
}
