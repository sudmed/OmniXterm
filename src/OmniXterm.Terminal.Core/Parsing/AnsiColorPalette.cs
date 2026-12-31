using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Terminal.Core.Parsing;

public static class AnsiColorPalette
{
    private static readonly uint[] s_palette256 = BuildPalette256();

    public static uint GetAnsi16Rgba(int index)
    {
        int clamped = Math.Clamp(index, 0, 15);
        return s_palette256[clamped];
    }

    public static uint Get256ColorRgba(int index)
    {
        int clamped = Math.Clamp(index, 0, 255);
        return s_palette256[clamped];
    }

    public static uint FromRgb(int red, int green, int blue)
    {
        byte r = (byte)Math.Clamp(red, 0, 255);
        byte g = (byte)Math.Clamp(green, 0, 255);
        byte b = (byte)Math.Clamp(blue, 0, 255);
        return new TerminalColor(r, g, b, 255).ToRgba();
    }

    private static uint[] BuildPalette256()
    {
        uint[] palette = new uint[256];
        FillStandard16(palette);
        FillColorCube(palette);
        FillGrayscaleRamp(palette);
        return palette;
    }

    private static void FillStandard16(uint[] palette)
    {
        palette[0] = FromRgb(0, 0, 0);
        palette[1] = FromRgb(205, 0, 0);
        palette[2] = FromRgb(0, 205, 0);
        palette[3] = FromRgb(205, 205, 0);
        palette[4] = FromRgb(0, 0, 238);
        palette[5] = FromRgb(205, 0, 205);
        palette[6] = FromRgb(0, 205, 205);
        palette[7] = FromRgb(229, 229, 229);
        palette[8] = FromRgb(127, 127, 127);
        palette[9] = FromRgb(255, 0, 0);
        palette[10] = FromRgb(0, 255, 0);
        palette[11] = FromRgb(255, 255, 0);
        palette[12] = FromRgb(92, 92, 255);
        palette[13] = FromRgb(255, 0, 255);
        palette[14] = FromRgb(0, 255, 255);
        palette[15] = FromRgb(255, 255, 255);
    }

    private static void FillColorCube(uint[] palette)
    {
        ReadOnlySpan<byte> levels = [0, 95, 135, 175, 215, 255];
        int idx = 16;
        for (int r = 0; r < 6; r++)
        {
            for (int g = 0; g < 6; g++)
            {
                for (int b = 0; b < 6; b++)
                {
                    palette[idx++] = FromRgb(levels[r], levels[g], levels[b]);
                }
            }
        }
    }

    private static void FillGrayscaleRamp(uint[] palette)
    {
        for (int i = 0; i < 24; i++)
        {
            byte level = (byte)(8 + (i * 10));
            palette[232 + i] = FromRgb(level, level, level);
        }
    }
}
