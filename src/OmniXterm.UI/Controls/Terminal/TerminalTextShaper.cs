using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public sealed class TerminalTextShaper
{
    private static readonly IReadOnlyList<FontFeature> LigaturesEnabledFeatures =
    [
        new FontFeature { Tag = "liga", Value = 1 },
        new FontFeature { Tag = "calt", Value = 1 },
    ];

    private static readonly IReadOnlyList<FontFeature> LigaturesDisabledFeatures =
    [
        new FontFeature { Tag = "liga", Value = 0 },
        new FontFeature { Tag = "calt", Value = 0 },
    ];

    private readonly Dictionary<TypefaceKey, IGlyphTypeface?> _typefaceCache = new();

    public FontFamily PrimaryFontFamily { get; private set; } = new("Cascadia Code, Consolas, Courier New");

    public void ConfigureFont(string fontFamilyName)
    {
        string resolved = string.IsNullOrWhiteSpace(fontFamilyName)
            ? "Cascadia Code, Consolas, Courier New"
            : $"{fontFamilyName}, Consolas, Courier New";

        if (string.Equals(PrimaryFontFamily.Name, resolved, StringComparison.Ordinal))
        {
            return;
        }

        PrimaryFontFamily = new FontFamily(resolved);
        _typefaceCache.Clear();
    }

    public Typeface GetTypeface(CellAttributes attributes)
    {
        FontWeight weight = (attributes & CellAttributes.Bold) != 0 ? FontWeight.Bold : FontWeight.Normal;
        FontStyle style = (attributes & CellAttributes.Italic) != 0 ? FontStyle.Italic : FontStyle.Normal;
        return new Typeface(PrimaryFontFamily, style, weight);
    }

    public IGlyphTypeface? ResolveGlyphTypeface(int rune, CellAttributes attributes)
    {
        FontWeight weight = (attributes & CellAttributes.Bold) != 0 ? FontWeight.Bold : FontWeight.Normal;
        FontStyle style = (attributes & CellAttributes.Italic) != 0 ? FontStyle.Italic : FontStyle.Normal;

        IGlyphTypeface? primary = GetCachedPrimaryTypeface(weight, style);
        if (primary is not null && primary.TryGetGlyph((uint)rune, out ushort glyph) && glyph != 0)
        {
            return primary;
        }

        if (FontManager.Current.TryMatchCharacter(
                rune,
                style,
                weight,
                FontStretch.Normal,
                PrimaryFontFamily,
                CultureInfo.InvariantCulture,
                out Typeface matched) &&
            FontManager.Current.TryGetGlyphTypeface(matched, out IGlyphTypeface? fallback) &&
            fallback is not null)
        {
            return fallback;
        }

        return primary;
    }

    public GlyphRun? ShapeRun(
        ReadOnlySpan<TerminalCell> cells,
        int startColumn,
        int cellCount,
        IGlyphTypeface glyphTypeface,
        TerminalCellMetrics metrics,
        bool enableLigatures,
        Point baselineOrigin)
    {
        if (cellCount <= 0)
        {
            return null;
        }

        (string text, int[] charToCellSpan) = BuildRunText(cells.Slice(startColumn, cellCount));
        if (text.Length == 0)
        {
            return null;
        }

        ReadOnlyMemory<char> textMemory = text.AsMemory();
        IReadOnlyList<FontFeature> features = enableLigatures ? LigaturesEnabledFeatures : LigaturesDisabledFeatures;
        var options = new TextShaperOptions(glyphTypeface, features, metrics.FontSize);
        ShapedBuffer shaped = TextShaper.Current.ShapeText(textMemory, options);
        if (shaped.Length == 0)
        {
            return null;
        }

        GlyphInfo[] alignedGlyphs = AlignGlyphAdvancesToCellGrid(shaped, charToCellSpan, metrics.CellWidth);
        return new GlyphRun(glyphTypeface, metrics.FontSize, textMemory, alignedGlyphs, baselineOrigin, biDiLevel: 0);
    }

    private IGlyphTypeface? GetCachedPrimaryTypeface(FontWeight weight, FontStyle style)
    {
        var key = new TypefaceKey(weight, style);
        if (_typefaceCache.TryGetValue(key, out IGlyphTypeface? cached))
        {
            return cached;
        }

        var typeface = new Typeface(PrimaryFontFamily, style, weight);
        if (!FontManager.Current.TryGetGlyphTypeface(typeface, out IGlyphTypeface? resolved))
        {
            FontManager.Current.TryGetGlyphTypeface(Typeface.Default, out resolved);
        }

        _typefaceCache[key] = resolved;
        return resolved;
    }

    private static (string Text, int[] CharToCellSpan) BuildRunText(ReadOnlySpan<TerminalCell> runCells)
    {
        var sb = new StringBuilder(runCells.Length);
        var cellSpans = new List<int>(runCells.Length);
        Span<char> utf16 = stackalloc char[2];

        for (int i = 0; i < runCells.Length; i++)
        {
            TerminalCell cell = runCells[i];
            if ((cell.Attributes & CellAttributes.WideContinuation) != 0 || cell.Width == 0)
            {
                continue;
            }

            int runeValue = cell.Rune == 0 ? ' ' : cell.Rune;
            int width = Math.Max(1, (int)cell.Width);

            if (Rune.TryCreate(runeValue, out Rune scalar))
            {
                int written = scalar.EncodeToUtf16(utf16);
                sb.Append(utf16[..written]);
                for (int k = 0; k < written; k++)
                {
                    cellSpans.Add(k == 0 ? width : 0);
                }
            }
            else
            {
                sb.Append(' ');
                cellSpans.Add(width);
            }
        }

        return (sb.ToString(), cellSpans.ToArray());
    }

    private static GlyphInfo[] AlignGlyphAdvancesToCellGrid(
        ShapedBuffer shaped,
        int[] charToCellSpan,
        double cellWidth)
    {
        int glyphCount = shaped.Length;
        var result = new GlyphInfo[glyphCount];
        int totalChars = charToCellSpan.Length;

        for (int i = 0; i < glyphCount; i++)
        {
            GlyphInfo glyph = shaped[i];
            int clusterStart = Math.Clamp(glyph.GlyphCluster, 0, totalChars);
            int clusterEnd = i + 1 < glyphCount
                ? Math.Clamp(shaped[i + 1].GlyphCluster, clusterStart, totalChars)
                : totalChars;

            int cellsInCluster = 0;
            for (int c = clusterStart; c < clusterEnd; c++)
            {
                cellsInCluster += charToCellSpan[c];
            }

            double targetAdvance = cellsInCluster * cellWidth;
            result[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, targetAdvance, glyph.GlyphOffset);
        }

        return result;
    }

    private readonly record struct TypefaceKey(FontWeight Weight, FontStyle Style);
}
