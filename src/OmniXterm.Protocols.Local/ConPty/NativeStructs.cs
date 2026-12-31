using System.Runtime.InteropServices;

namespace OmniXterm.Protocols.Local.ConPty;

internal static class NativeConstants
{
    public const int ErrorInsufficientBuffer = 122;
    public const int ErrorBrokenPipe = 109;
    public const int ErrorOperationAborted = 995;
    public const int ErrorInvalidHandle = 6;
    public const int ErrorNoData = 232;

    public const uint CreateSuspended = 0x00000004;
    public const uint CreateUnicodeEnvironment = 0x00000400;
    public const uint ExtendedStartupInfoPresent = 0x00080000;
    public const int StartfUseStdHandles = 0x00000100;

    public const uint JobObjectLimitKillOnJobClose = 0x00002000;
    public const int JobObjectExtendedLimitInformationClass = 9;

    public const uint StillActive = 259;
    public const uint WaitObject0 = 0x00000000;
    public const uint WaitTimeout = 0x00000102;
    public const uint ResumeThreadFailed = 0xFFFFFFFF;

    public static readonly IntPtr ProcThreadAttributePseudoConsole = new(0x00020016);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct Coord
{
    public short X { get; }
    public short Y { get; }

    public Coord(short x, short y)
    {
        X = x;
        Y = y;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct StartupInfo
{
    public int Cb;
    public IntPtr LpReserved;
    public IntPtr LpDesktop;
    public IntPtr LpTitle;
    public int DwX;
    public int DwY;
    public int DwXSize;
    public int DwYSize;
    public int DwXCountChars;
    public int DwYCountChars;
    public int DwFillAttribute;
    public int DwFlags;
    public short WShowWindow;
    public short CbReserved2;
    public IntPtr LpReserved2;
    public IntPtr HStdInput;
    public IntPtr HStdOutput;
    public IntPtr HStdError;
}

[StructLayout(LayoutKind.Sequential)]
internal struct StartupInfoEx
{
    public StartupInfo StartupInfo;
    public IntPtr LpAttributeList;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessInformation
{
    public IntPtr HProcess;
    public IntPtr HThread;
    public uint DwProcessId;
    public uint DwThreadId;
}

[StructLayout(LayoutKind.Sequential)]
internal struct JobObjectBasicLimitInformation
{
    public long PerProcessUserTimeLimit;
    public long PerJobUserTimeLimit;
    public uint LimitFlags;
    public nuint MinimumWorkingSetSize;
    public nuint MaximumWorkingSetSize;
    public uint ActiveProcessLimit;
    public nuint Affinity;
    public uint PriorityClass;
    public uint SchedulingClass;
}

[StructLayout(LayoutKind.Sequential)]
internal struct IoCounters
{
    public ulong ReadOperationCount;
    public ulong WriteOperationCount;
    public ulong OtherOperationCount;
    public ulong ReadTransferCount;
    public ulong WriteTransferCount;
    public ulong OtherTransferCount;
}

[StructLayout(LayoutKind.Sequential)]
internal struct JobObjectExtendedLimitInformation
{
    public JobObjectBasicLimitInformation BasicLimitInformation;
    public IoCounters IoInfo;
    public nuint ProcessMemoryLimit;
    public nuint JobMemoryLimit;
    public nuint PeakProcessMemoryUsed;
    public nuint PeakJobMemoryUsed;
}
