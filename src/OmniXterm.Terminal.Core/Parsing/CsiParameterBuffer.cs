using System.Runtime.CompilerServices;

namespace OmniXterm.Terminal.Core.Parsing;

public sealed class CsiParameterBuffer
{
    public const int MaxParameters = 32;
    public const int MaxValues = 64;
    public const int MaxParameterValue = 999_999;

    private readonly int[] _values = new int[MaxValues];
    private readonly byte[] _groupStarts = new byte[MaxParameters];
    private readonly byte[] _groupCounts = new byte[MaxParameters];

    private int _paramCount;
    private int _valueCount;
    private int _currentValue;
    private bool _hasCurrentDigit;
    private bool _inSequence;
    private bool _overflowed;
    private bool _finalized;

    public int ParameterCount => _paramCount;

    public byte PrivateMarker { get; private set; }

    public byte IntermediateCount { get; private set; }

    public byte FirstIntermediate { get; private set; }

    public bool HasOverflowedIntermediates { get; private set; }

    public void Clear()
    {
        _paramCount = 0;
        _valueCount = 0;
        _currentValue = 0;
        _hasCurrentDigit = false;
        _inSequence = false;
        _overflowed = false;
        _finalized = false;
        PrivateMarker = 0;
        IntermediateCount = 0;
        FirstIntermediate = 0;
        HasOverflowedIntermediates = false;
    }

    public void Collect(byte value)
    {
        if (value is >= 0x3C and <= 0x3F)
        {
            if (PrivateMarker == 0)
            {
                PrivateMarker = value;
            }
            else
            {
                HasOverflowedIntermediates = true;
            }

            return;
        }

        if (IntermediateCount == 0)
        {
            FirstIntermediate = value;
            IntermediateCount = 1;
        }
        else if (IntermediateCount < 2)
        {
            IntermediateCount = 2;
        }
        else
        {
            HasOverflowedIntermediates = true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushParamByte(byte value)
    {
        if ((uint)(value - '0') <= 9)
        {
            EnsureActiveGroup();
            _hasCurrentDigit = true;
            int next = (_currentValue * 10) + (value - '0');
            _currentValue = next > MaxParameterValue ? MaxParameterValue : next;
            return;
        }

        if (value == ';')
        {
            EnsureActiveGroup();
            CommitCurrentValue();
            StartNextGroup();
            return;
        }

        if (value == ':')
        {
            EnsureActiveGroup();
            CommitCurrentValue();
        }
    }

    public void FinalizeParameters()
    {
        if (_finalized)
        {
            return;
        }

        _finalized = true;
        if (_inSequence)
        {
            CommitCurrentValue();
        }
    }

    public bool TryLoadFast(ReadOnlySpan<byte> paramSpan, byte privateMarker)
    {
        Clear();
        PrivateMarker = privateMarker;
        if (paramSpan.IsEmpty)
        {
            _finalized = true;
            return true;
        }

        _groupStarts[0] = 0;
        _groupCounts[0] = 0;
        int pCount = 1;
        int vCount = 0;
        int current = 0;
        bool hasDigit = false;

        for (int i = 0; i < paramSpan.Length; i++)
        {
            byte b = paramSpan[i];
            uint d = (uint)(b - '0');
            if (d <= 9)
            {
                hasDigit = true;
                int next = (current * 10) + (int)d;
                current = next > MaxParameterValue ? MaxParameterValue : next;
            }
            else if (!TryCommitFastSeparator(b, ref current, ref hasDigit, ref pCount, ref vCount))
            {
                return false;
            }
        }

        if (vCount >= MaxValues)
        {
            return false;
        }

        _values[vCount++] = hasDigit ? current : -1;
        _groupCounts[pCount - 1]++;
        _paramCount = pCount;
        _valueCount = vCount;
        _finalized = true;
        return true;
    }

    private bool TryCommitFastSeparator(
        byte separator,
        ref int current,
        ref bool hasDigit,
        ref int pCount,
        ref int vCount)
    {
        if (separator is not ((byte)';' or (byte)':') || vCount >= MaxValues)
        {
            return false;
        }

        _values[vCount++] = hasDigit ? current : -1;
        _groupCounts[pCount - 1]++;
        current = 0;
        hasDigit = false;

        if (separator == (byte)';')
        {
            if (pCount >= MaxParameters)
            {
                return false;
            }

            _groupStarts[pCount] = (byte)vCount;
            _groupCounts[pCount] = 0;
            pCount++;
        }

        return true;
    }

    public int GetParamOrDefault(int groupIndex, int defaultValue)
    {
        if ((uint)groupIndex >= (uint)_paramCount)
        {
            return defaultValue;
        }

        int value = _values[_groupStarts[groupIndex]];
        return value < 0 ? defaultValue : value;
    }

    public int GetParamOrDefaultPositive(int groupIndex, int defaultValue)
    {
        int value = GetParamOrDefault(groupIndex, defaultValue);
        return value <= 0 ? defaultValue : value;
    }

    public int GetSubParamCount(int groupIndex)
    {
        return (uint)groupIndex < (uint)_paramCount ? _groupCounts[groupIndex] : 0;
    }

    public int GetSubParam(int groupIndex, int subIndex, int defaultValue = -1)
    {
        if ((uint)groupIndex >= (uint)_paramCount)
        {
            return defaultValue;
        }

        if ((uint)subIndex >= _groupCounts[groupIndex])
        {
            return defaultValue;
        }

        int value = _values[_groupStarts[groupIndex] + subIndex];
        return value < 0 ? defaultValue : value;
    }

    private void EnsureActiveGroup()
    {
        if (_inSequence)
        {
            return;
        }

        _inSequence = true;
        StartNextGroup();
    }

    private void StartNextGroup()
    {
        if (_paramCount < MaxParameters && _valueCount < MaxValues)
        {
            _groupStarts[_paramCount] = (byte)_valueCount;
            _groupCounts[_paramCount] = 0;
            _paramCount++;
        }
        else
        {
            _overflowed = true;
        }
    }

    private void CommitCurrentValue()
    {
        int committed = _hasCurrentDigit ? _currentValue : -1;
        _currentValue = 0;
        _hasCurrentDigit = false;

        if (_overflowed || _paramCount == 0 || _valueCount >= MaxValues)
        {
            _overflowed = true;
            return;
        }

        _values[_valueCount++] = committed;
        _groupCounts[_paramCount - 1]++;
    }
}
