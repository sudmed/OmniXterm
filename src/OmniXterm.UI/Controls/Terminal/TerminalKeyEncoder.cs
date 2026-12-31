using System.Text;
using Avalonia.Input;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.UI.Controls.Terminal;

public static class TerminalKeyEncoder
{
    private const string BracketedPasteStart = "\x1b[200~";
    private const string BracketedPasteEnd = "\x1b[201~";
    private const string BracketedPasteStartC1 = "\u009b200~";
    private const string BracketedPasteEndC1 = "\u009b201~";

    public static bool TryEncodeKey(
        Key key,
        KeyModifiers modifiers,
        TerminalModeFlags activeModes,
        out byte[] encoded)
    {
        bool appCursor = (activeModes & TerminalModeFlags.ApplicationCursorKeys) != 0;
        int xtermMod = GetXtermModifierCode(modifiers);

        if (TryEncodeNavigationOrFunctionKey(key, xtermMod, appCursor, out string? sequence))
        {
            encoded = Encoding.ASCII.GetBytes(sequence);
            return true;
        }

        if (TryEncodeEditingOrControlKey(key, modifiers, out encoded))
        {
            return true;
        }

        encoded = [];
        return false;
    }

    public static byte[] EncodeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] < 0x20 || text[i] == 0x7F)
            {
                return [];
            }
        }

        return Encoding.UTF8.GetBytes(text);
    }

    public static byte[] EncodePastePayload(string text, TerminalModeFlags activeModes)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        string normalized = text.Replace("\r\n", "\r", StringComparison.Ordinal)
            .Replace("\n", "\r", StringComparison.Ordinal);

        if ((activeModes & TerminalModeFlags.BracketedPaste) != 0)
        {
            string safe = SanitizeBracketedPastePayload(normalized);
            return Encoding.UTF8.GetBytes($"{BracketedPasteStart}{safe}{BracketedPasteEnd}");
        }

        return Encoding.UTF8.GetBytes(normalized);
    }

    private static string SanitizeBracketedPastePayload(string text)
    {
        string current = text;
        while (true)
        {
            string next = current
                .Replace(BracketedPasteStart, string.Empty, StringComparison.Ordinal)
                .Replace(BracketedPasteEnd, string.Empty, StringComparison.Ordinal)
                .Replace(BracketedPasteStartC1, string.Empty, StringComparison.Ordinal)
                .Replace(BracketedPasteEndC1, string.Empty, StringComparison.Ordinal);

            if (next.Length == current.Length)
            {
                return next;
            }

            current = next;
        }
    }

    public static bool IsMouseReportingActive(TerminalModeFlags modes)
    {
        const TerminalModeFlags mask =
            TerminalModeFlags.MouseX10 |
            TerminalModeFlags.MouseNormal |
            TerminalModeFlags.MouseButtonEvent |
            TerminalModeFlags.MouseAnyEvent;
        return (modes & mask) != 0;
    }

    public static byte[] EncodeMouseSgr(
        int buttonCode,
        int column1Based,
        int row1Based,
        bool isRelease,
        KeyModifiers modifiers)
    {
        int code = buttonCode;
        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            code |= 4;
        }

        if ((modifiers & KeyModifiers.Alt) != 0)
        {
            code |= 8;
        }

        if ((modifiers & KeyModifiers.Control) != 0)
        {
            code |= 16;
        }

        int col = Math.Max(1, column1Based);
        int row = Math.Max(1, row1Based);
        char terminator = isRelease ? 'm' : 'M';
        return Encoding.ASCII.GetBytes($"\x1b[<{code};{col};{row}{terminator}");
    }

    private static int GetXtermModifierCode(KeyModifiers modifiers)
    {
        int value = 1;
        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            value += 1;
        }

        if ((modifiers & KeyModifiers.Alt) != 0)
        {
            value += 2;
        }

        if ((modifiers & KeyModifiers.Control) != 0)
        {
            value += 4;
        }

        return value;
    }

    private static bool TryEncodeNavigationOrFunctionKey(
        Key key,
        int xtermMod,
        bool appCursor,
        out string sequence)
    {
        sequence = key switch
        {
            Key.Up => FormatCursorKey('A', xtermMod, appCursor),
            Key.Down => FormatCursorKey('B', xtermMod, appCursor),
            Key.Right => FormatCursorKey('C', xtermMod, appCursor),
            Key.Left => FormatCursorKey('D', xtermMod, appCursor),
            Key.Home => FormatCursorKey('H', xtermMod, appCursor),
            Key.End => FormatCursorKey('F', xtermMod, appCursor),
            Key.Insert => FormatTildeKey(2, xtermMod),
            Key.Delete => FormatTildeKey(3, xtermMod),
            Key.PageUp => FormatTildeKey(5, xtermMod),
            Key.PageDown => FormatTildeKey(6, xtermMod),
            Key.F1 => FormatSs3FunctionKey('P', xtermMod),
            Key.F2 => FormatSs3FunctionKey('Q', xtermMod),
            Key.F3 => FormatSs3FunctionKey('R', xtermMod),
            Key.F4 => FormatSs3FunctionKey('S', xtermMod),
            Key.F5 => FormatTildeKey(15, xtermMod),
            Key.F6 => FormatTildeKey(17, xtermMod),
            Key.F7 => FormatTildeKey(18, xtermMod),
            Key.F8 => FormatTildeKey(19, xtermMod),
            Key.F9 => FormatTildeKey(20, xtermMod),
            Key.F10 => FormatTildeKey(21, xtermMod),
            Key.F11 => FormatTildeKey(23, xtermMod),
            Key.F12 => FormatTildeKey(24, xtermMod),
            _ => string.Empty,
        };

        return sequence.Length > 0;
    }

    private static bool TryEncodeEditingOrControlKey(Key key, KeyModifiers modifiers, out byte[] encoded)
    {
        bool ctrl = (modifiers & KeyModifiers.Control) != 0;
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;

        if (key is Key.Enter or Key.Return)
        {
            encoded = alt ? [(byte)0x1B, (byte)'\r'] : [(byte)'\r'];
            return true;
        }

        if (key == Key.Tab)
        {
            encoded = shift ? "\x1b[Z"u8.ToArray() : [(byte)'\t'];
            return true;
        }

        if (key == Key.Back)
        {
            encoded = ctrl ? [(byte)0x08] : alt ? [(byte)0x1B, (byte)0x7F] : [(byte)0x7F];
            return true;
        }

        if (key == Key.Escape)
        {
            encoded = [(byte)0x1B];
            return true;
        }

        if (ctrl && !alt && TryEncodeCtrlCombo(key, shift, out byte ctrlByte))
        {
            encoded = [ctrlByte];
            return true;
        }

        if (alt && !ctrl && TryEncodeAltAscii(key, shift, out byte asciiByte))
        {
            encoded = [(byte)0x1B, asciiByte];
            return true;
        }

        encoded = [];
        return false;
    }

    private static bool TryEncodeCtrlCombo(Key key, bool shift, out byte ctrlByte)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            ctrlByte = (byte)(key - Key.A + 1);
            return true;
        }

        ctrlByte = key switch
        {
            Key.Space => 0x00,
            Key.D2 when shift => 0x00,
            Key.OemOpenBrackets => 0x1B,
            Key.OemPipe => 0x1C,
            Key.OemCloseBrackets => 0x1D,
            Key.D6 when shift => 0x1E,
            Key.OemMinus when shift => 0x1F,
            _ => 0xFF,
        };

        return ctrlByte != 0xFF;
    }

    private static bool TryEncodeAltAscii(Key key, bool shift, out byte asciiByte)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            asciiByte = (byte)((shift ? 'A' : 'a') + (key - Key.A));
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9 && !shift)
        {
            asciiByte = (byte)('0' + (key - Key.D0));
            return true;
        }

        asciiByte = 0;
        return false;
    }

    private static string FormatCursorKey(char finalChar, int xtermMod, bool appCursor)
    {
        if (xtermMod > 1)
        {
            return $"\x1b[1;{xtermMod}{finalChar}";
        }

        return appCursor ? $"\x1bO{finalChar}" : $"\x1b[{finalChar}";
    }

    private static string FormatSs3FunctionKey(char finalChar, int xtermMod)
    {
        return xtermMod > 1 ? $"\x1b[1;{xtermMod}{finalChar}" : $"\x1bO{finalChar}";
    }

    private static string FormatTildeKey(int code, int xtermMod)
    {
        return xtermMod > 1 ? $"\x1b[{code};{xtermMod}~" : $"\x1b[{code}~";
    }
}
