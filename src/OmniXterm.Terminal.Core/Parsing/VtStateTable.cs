using System.Runtime.CompilerServices;

namespace OmniXterm.Terminal.Core.Parsing;

internal static class VtStateTable
{
    private const int StateCount = 14;
    private const int TableSize = StateCount * 256;
    private static readonly byte[] s_table = BuildTable();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Lookup(VtParserState state, byte input)
    {
        return s_table[((int)state << 8) | input];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VtParserState GetNextState(byte entry) => (VtParserState)(entry >> 4);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VtAction GetAction(byte entry) => (VtAction)(entry & 0x0F);

    private static byte Pack(VtParserState nextState, VtAction action)
    {
        return (byte)(((int)nextState << 4) | (int)action);
    }

    private static byte[] BuildTable()
    {
        byte[] table = new byte[TableSize];
        PopulateDefaults(table);
        PopulateGround(table);
        PopulateEscapeStates(table);
        PopulateCsiStates(table);
        PopulateDcsStates(table);
        PopulateOscAndStringStates(table);
        ApplyAnywhereTransitions(table);
        return table;
    }

    private static void PopulateDefaults(byte[] table)
    {
        for (int s = 0; s < StateCount; s++)
        {
            VtParserState state = (VtParserState)s;
            byte stay = Pack(state, VtAction.None);
            SetRange(table, state, 0x00, 0xFF, stay);
        }
    }

    private static void PopulateGround(byte[] table)
    {
        SetC0Execute(table, VtParserState.Ground);
        SetRange(table, VtParserState.Ground, 0x20, 0x7E, Pack(VtParserState.Ground, VtAction.Print));
        SetRange(table, VtParserState.Ground, 0x80, 0xFF, Pack(VtParserState.Ground, VtAction.Print));
    }

    private static void PopulateEscapeStates(byte[] table)
    {
        SetC0Execute(table, VtParserState.Escape);
        SetRange(table, VtParserState.Escape, 0x20, 0x2F, Pack(VtParserState.EscapeIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.Escape, 0x30, 0x7E, Pack(VtParserState.Ground, VtAction.EscDispatch));
        SetSingle(table, VtParserState.Escape, 0x50, Pack(VtParserState.DcsEntry, VtAction.None));
        SetSingle(table, VtParserState.Escape, 0x58, Pack(VtParserState.SosPmApcString, VtAction.None));
        SetSingle(table, VtParserState.Escape, 0x5B, Pack(VtParserState.CsiEntry, VtAction.None));
        SetSingle(table, VtParserState.Escape, 0x5D, Pack(VtParserState.OscString, VtAction.None));
        SetSingle(table, VtParserState.Escape, 0x5E, Pack(VtParserState.SosPmApcString, VtAction.None));
        SetSingle(table, VtParserState.Escape, 0x5F, Pack(VtParserState.SosPmApcString, VtAction.None));

        SetC0Execute(table, VtParserState.EscapeIntermediate);
        SetRange(table, VtParserState.EscapeIntermediate, 0x20, 0x2F, Pack(VtParserState.EscapeIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.EscapeIntermediate, 0x30, 0x7E, Pack(VtParserState.Ground, VtAction.EscDispatch));
    }

    private static void PopulateCsiStates(byte[] table)
    {
        SetC0Execute(table, VtParserState.CsiEntry);
        SetRange(table, VtParserState.CsiEntry, 0x20, 0x2F, Pack(VtParserState.CsiIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.CsiEntry, 0x30, 0x3B, Pack(VtParserState.CsiParam, VtAction.Param));
        SetRange(table, VtParserState.CsiEntry, 0x3C, 0x3F, Pack(VtParserState.CsiParam, VtAction.Collect));
        SetRange(table, VtParserState.CsiEntry, 0x40, 0x7E, Pack(VtParserState.Ground, VtAction.CsiDispatch));

        SetC0Execute(table, VtParserState.CsiParam);
        SetRange(table, VtParserState.CsiParam, 0x20, 0x2F, Pack(VtParserState.CsiIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.CsiParam, 0x30, 0x3B, Pack(VtParserState.CsiParam, VtAction.Param));
        SetRange(table, VtParserState.CsiParam, 0x3C, 0x3F, Pack(VtParserState.CsiIgnore, VtAction.None));
        SetRange(table, VtParserState.CsiParam, 0x40, 0x7E, Pack(VtParserState.Ground, VtAction.CsiDispatch));

        SetC0Execute(table, VtParserState.CsiIntermediate);
        SetRange(table, VtParserState.CsiIntermediate, 0x20, 0x2F, Pack(VtParserState.CsiIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.CsiIntermediate, 0x30, 0x3F, Pack(VtParserState.CsiIgnore, VtAction.None));
        SetRange(table, VtParserState.CsiIntermediate, 0x40, 0x7E, Pack(VtParserState.Ground, VtAction.CsiDispatch));

        SetC0Execute(table, VtParserState.CsiIgnore);
        SetRange(table, VtParserState.CsiIgnore, 0x40, 0x7E, Pack(VtParserState.Ground, VtAction.None));
    }

    private static void PopulateDcsStates(byte[] table)
    {
        SetRange(table, VtParserState.DcsEntry, 0x20, 0x2F, Pack(VtParserState.DcsIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.DcsEntry, 0x30, 0x3B, Pack(VtParserState.DcsParam, VtAction.Param));
        SetRange(table, VtParserState.DcsEntry, 0x3C, 0x3F, Pack(VtParserState.DcsParam, VtAction.Collect));
        SetRange(table, VtParserState.DcsEntry, 0x40, 0x7E, Pack(VtParserState.DcsPassthrough, VtAction.None));
        SetSingle(table, VtParserState.DcsEntry, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));

        SetRange(table, VtParserState.DcsParam, 0x20, 0x2F, Pack(VtParserState.DcsIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.DcsParam, 0x30, 0x3B, Pack(VtParserState.DcsParam, VtAction.Param));
        SetRange(table, VtParserState.DcsParam, 0x3C, 0x3F, Pack(VtParserState.DcsIgnore, VtAction.None));
        SetRange(table, VtParserState.DcsParam, 0x40, 0x7E, Pack(VtParserState.DcsPassthrough, VtAction.None));
        SetSingle(table, VtParserState.DcsParam, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));

        SetRange(table, VtParserState.DcsIntermediate, 0x20, 0x2F, Pack(VtParserState.DcsIntermediate, VtAction.Collect));
        SetRange(table, VtParserState.DcsIntermediate, 0x30, 0x3F, Pack(VtParserState.DcsIgnore, VtAction.None));
        SetRange(table, VtParserState.DcsIntermediate, 0x40, 0x7E, Pack(VtParserState.DcsPassthrough, VtAction.None));
        SetSingle(table, VtParserState.DcsIntermediate, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));

        SetRange(table, VtParserState.DcsPassthrough, 0x00, 0x7E, Pack(VtParserState.DcsPassthrough, VtAction.Put));
        SetRange(table, VtParserState.DcsPassthrough, 0x80, 0xFF, Pack(VtParserState.DcsPassthrough, VtAction.Put));
        SetSingle(table, VtParserState.DcsPassthrough, 0x7F, Pack(VtParserState.DcsPassthrough, VtAction.None));
        SetSingle(table, VtParserState.DcsPassthrough, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));

        SetSingle(table, VtParserState.DcsIgnore, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));
    }

    private static void PopulateOscAndStringStates(byte[] table)
    {
        SetRange(table, VtParserState.OscString, 0x20, 0x7E, Pack(VtParserState.OscString, VtAction.OscPut));
        SetRange(table, VtParserState.OscString, 0x80, 0xFF, Pack(VtParserState.OscString, VtAction.OscPut));
        SetSingle(table, VtParserState.OscString, VtControlBytes.Bel, Pack(VtParserState.Ground, VtAction.OscEnd));
        SetSingle(table, VtParserState.OscString, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.OscEnd));
        SetSingle(table, VtParserState.OscString, VtControlBytes.Esc, Pack(VtParserState.Escape, VtAction.OscEnd));
        SetSingle(table, VtParserState.OscString, VtControlBytes.Can, Pack(VtParserState.Ground, VtAction.OscCancel));
        SetSingle(table, VtParserState.OscString, VtControlBytes.Sub, Pack(VtParserState.Ground, VtAction.OscCancel));

        SetSingle(table, VtParserState.SosPmApcString, VtControlBytes.St, Pack(VtParserState.Ground, VtAction.None));
    }

    private static void ApplyAnywhereTransitions(byte[] table)
    {
        for (int s = 0; s < StateCount; s++)
        {
            VtParserState state = (VtParserState)s;
            if (state == VtParserState.OscString)
            {
                continue;
            }

            SetSingle(table, state, VtControlBytes.Can, Pack(VtParserState.Ground, VtAction.Execute));
            SetSingle(table, state, VtControlBytes.Sub, Pack(VtParserState.Ground, VtAction.Execute));
            SetSingle(table, state, VtControlBytes.Esc, Pack(VtParserState.Escape, VtAction.None));
        }
    }

    private static void SetC0Execute(byte[] table, VtParserState state)
    {
        byte execute = Pack(state, VtAction.Execute);
        SetRange(table, state, 0x00, 0x17, execute);
        SetSingle(table, state, 0x19, execute);
        SetRange(table, state, 0x1C, 0x1F, execute);
    }

    private static void SetRange(byte[] table, VtParserState state, int startInclusive, int endInclusive, byte entry)
    {
        int rowOffset = (int)state << 8;
        for (int i = startInclusive; i <= endInclusive; i++)
        {
            table[rowOffset | i] = entry;
        }
    }

    private static void SetSingle(byte[] table, VtParserState state, int value, byte entry)
    {
        table[((int)state << 8) | value] = entry;
    }
}
