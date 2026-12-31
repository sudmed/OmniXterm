using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OmniXterm.Contracts.Terminal;
using OmniXterm.Terminal.Core.Buffer;
using OmniXterm.Terminal.Core.Highlighting;
using OmniXterm.Terminal.Core.Parsing;
using OmniXterm.UI.Controls.Terminal;
using Xunit;

namespace OmniXterm.UiTests;

public sealed class TerminalHiDpiAndRenderingTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TerminalCellMetrics_Snaps_Grid_To_Physical_Pixels_Across_Win10_Dpi_Scales(double dpiScale)
    {
        TerminalCellMetrics metrics = TerminalCellMetrics.CreateFromRaw(8.37, 17.42, 13.8, 14.0, dpiScale);

        Assert.Equal(dpiScale, metrics.DpiScale);
        Assert.True(metrics.PhysicalCellWidthPx >= 1);
        Assert.True(metrics.PhysicalCellHeightPx >= 1);

        double physicalCellW = metrics.CellWidth * dpiScale;
        double physicalCellH = metrics.CellHeight * dpiScale;
        Assert.Equal(Math.Round(physicalCellW), physicalCellW, precision: 6);
        Assert.Equal(Math.Round(physicalCellH), physicalCellH, precision: 6);
        Assert.True(metrics.StrokeThickness * dpiScale >= 1.0 - 1e-6);

        for (int col = 0; col < 120; col += 7)
        {
            for (int row = 0; row < 40; row += 5)
            {
                Point origin = metrics.GetCellOrigin(col, row);
                double pxX = origin.X * dpiScale;
                double pxY = origin.Y * dpiScale;
                Assert.Equal(Math.Round(pxX), pxX, precision: 6);
                Assert.Equal(Math.Round(pxY), pxY, precision: 6);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    [InlineData(1.5, true)]
    [InlineData(2.0, true)]
    [InlineData(1.5, false)]
    public void TerminalControl_Renders_TrueColor_Ligatures_And_Highlights_At_HiDpi(
        double dpiScale,
        bool enableLigatures)
    {
        using var buffer = new TerminalScreenBuffer(columns: 80, rows: 24);
        var parser = new VtTerminalParser(buffer);
        var highlightEngine = new RegexTerminalHighlightEngine(HighlightProfile.LogLevels | HighlightProfile.NetworkAddresses);

        string vtStream =
            "\x1b[38;2;255;128;64m\x1b[48;2;16;32;48mTrueColor => -> !== >= 10.20.30.40\r\n" +
            "\x1b[1;3;4;9mBold Italic Underline Strike ERROR\x1b[0m\r\n" +
            "\x1b[7mInverse\x1b[27m \x1b[2mDim\x1b[22m \x1b[38;5;196m256Color\x1b[0m";
        parser.Feed(Encoding.UTF8.GetBytes(vtStream));

        TerminalCell cellBeforeRender = buffer.GetViewportRowSpan(1)[29];

        var control = new TerminalControl
        {
            Width = 640,
            Height = 360,
            ScreenBuffer = buffer,
            HighlightEngine = highlightEngine,
            DpiScaleOverride = dpiScale,
            Options = new TerminalViewOptions(EnableLigatures: enableLigatures),
        };

        var window = new Window
        {
            Width = 640,
            Height = 360,
            Content = control,
        };

        window.Show();
        WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(dpiScale, control.Metrics.DpiScale);
        Assert.Equal(Math.Round(control.Metrics.CellWidth * dpiScale), control.Metrics.CellWidth * dpiScale, precision: 6);

        // Highlight engine must overlay visually without mutating underlying IScreenBuffer cells.
        TerminalCell cellAfterRender = buffer.GetViewportRowSpan(1)[29];
        Assert.Equal(cellBeforeRender, cellAfterRender);

        window.Close();
    }

    [Fact]
    public void TerminalPalette_Resolves_TrueColor_Inverse_Dim_And_Hidden()
    {
        var palette = new TerminalPalette();
        uint fg = new TerminalColor(200, 100, 50).ToRgba();
        uint bg = new TerminalColor(10, 20, 30).ToRgba();

        var normalCell = new TerminalCell('A', fg, bg, CellAttributes.None, 1);
        palette.ResolveCellColors(normalCell, out Color normalFg, out Color normalBg);
        Assert.Equal(Color.FromRgb(200, 100, 50), normalFg);
        Assert.Equal(Color.FromRgb(10, 20, 30), normalBg);

        var inverseCell = normalCell with { Attributes = CellAttributes.Inverse };
        palette.ResolveCellColors(inverseCell, out Color invFg, out Color invBg);
        Assert.Equal(normalBg, invFg);
        Assert.Equal(normalFg, invBg);

        var dimCell = normalCell with { Attributes = CellAttributes.Dim };
        palette.ResolveCellColors(dimCell, out Color dimFg, out _);
        Assert.True(dimFg.R < normalFg.R);

        var hiddenCell = normalCell with { Attributes = CellAttributes.Hidden };
        palette.ResolveCellColors(hiddenCell, out Color hidFg, out Color hidBg);
        Assert.Equal(hidBg, hidFg);
    }
}
