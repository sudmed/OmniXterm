using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OmniXterm.Contracts.Terminal;

namespace OmniXterm.Protocols.Local.ConPty;

internal sealed record ConPtyLaunchResult(
    SafePseudoConsoleHandle PseudoConsole,
    SafeFileHandle InputWrite,
    SafeFileHandle OutputRead,
    SafeProcessHandle Process,
    SafeJobObjectHandle? JobObject,
    int ProcessId)
{
    public void TerminateAndDispose()
    {
        if (JobObject is { IsInvalid: false, IsClosed: false })
        {
            NativeMethods.TerminateJobObject(JobObject, 1);
        }
        else if (Process is { IsInvalid: false, IsClosed: false })
        {
            NativeMethods.TerminateProcess(Process, 1);
        }

        InputWrite.Dispose();
        PseudoConsole.Dispose();
        OutputRead.Dispose();
        JobObject?.Dispose();
        Process.Dispose();
    }
}

internal static class ConPtyProcessLauncher
{
    public static ConPtyLaunchResult Launch(PtyOptions options, short columns, short rows)
    {
        ArgumentNullException.ThrowIfNull(options);

        string commandLine = ConPtyProcessConfig.BuildCommandLine(options.ExecutablePath, options.Arguments);
        string? workingDir = ValidateWorkingDirectory(options.WorkingDirectory);
        char[] environmentBlock = ConPtyProcessConfig.BuildEnvironmentBlock(options);

        SafeFileHandle? ptyInputWrite = null;
        SafeFileHandle? ptyOutputRead = null;
        SafePseudoConsoleHandle? pseudoConsole = null;
        SafeJobObjectHandle? jobObject = null;
        SafeProcessHandle? processHandle = null;

        try
        {
            (pseudoConsole, ptyInputWrite, ptyOutputRead) = CreatePseudoConsoleWithPipes(columns, rows);
            if (options.KillProcessTreeOnClose)
            {
                jobObject = CreateKillOnCloseJobObject();
            }

            (processHandle, int processId) = SpawnChildProcess(
                options.ExecutablePath,
                commandLine,
                workingDir,
                environmentBlock,
                pseudoConsole,
                jobObject);

            var result = new ConPtyLaunchResult(
                pseudoConsole, ptyInputWrite, ptyOutputRead, processHandle, jobObject, processId);

            (pseudoConsole, ptyInputWrite, ptyOutputRead, processHandle, jobObject) = (null, null, null, null, null);
            return result;
        }
        finally
        {
            processHandle?.Dispose();
            jobObject?.Dispose();
            ptyInputWrite?.Dispose();
            pseudoConsole?.Dispose();
            ptyOutputRead?.Dispose();
        }
    }

    private static (SafePseudoConsoleHandle PseudoConsole, SafeFileHandle InputWrite, SafeFileHandle OutputRead)
        CreatePseudoConsoleWithPipes(short columns, short rows)
    {
        CreateAnonymousPipe(out SafeFileHandle ptyInputRead, out SafeFileHandle ptyInputWrite);
        SafeFileHandle? ptyOutputRead = null;
        SafeFileHandle? ptyOutputWrite = null;
        try
        {
            CreateAnonymousPipe(out ptyOutputRead, out ptyOutputWrite);
            SafePseudoConsoleHandle pseudoConsole = CreatePseudoConsoleHandle(columns, rows, ptyInputRead, ptyOutputWrite);
            return (pseudoConsole, ptyInputWrite, ptyOutputRead);
        }
        catch
        {
            ptyInputWrite.Dispose();
            ptyOutputRead?.Dispose();
            throw;
        }
        finally
        {
            ptyInputRead.Dispose();
            ptyOutputWrite?.Dispose();
        }
    }

    private static string? ValidateWorkingDirectory(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return null;
        }

        if (workingDirectory.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Working directory must not contain NUL characters.", nameof(workingDirectory));
        }

        if (!Directory.Exists(workingDirectory))
        {
            throw new DirectoryNotFoundException($"Working directory not found: '{workingDirectory}'.");
        }

        return workingDirectory;
    }

    private static void CreateAnonymousPipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe)
    {
        if (!NativeMethods.CreatePipe(out readPipe, out writePipe, IntPtr.Zero, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe failed.");
        }
    }

    private static SafePseudoConsoleHandle CreatePseudoConsoleHandle(
        short columns,
        short rows,
        SafeFileHandle ptyInputRead,
        SafeFileHandle ptyOutputWrite)
    {
        int hr = NativeMethods.CreatePseudoConsole(
            new Coord(columns, rows),
            ptyInputRead,
            ptyOutputWrite,
            0,
            out IntPtr rawHandle);

        if (hr != 0 || rawHandle == IntPtr.Zero)
        {
            throw Marshal.GetExceptionForHR(hr)
                ?? new Win32Exception(Marshal.GetLastWin32Error(), $"CreatePseudoConsole failed with HRESULT 0x{hr:X8}.");
        }

        return new SafePseudoConsoleHandle(rawHandle, ownsHandle: true);
    }

    private static SafeJobObjectHandle CreateKillOnCloseJobObject()
    {
        IntPtr rawJob = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (rawJob == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed.");
        }

        var jobHandle = new SafeJobObjectHandle(rawJob, ownsHandle: true);
        try
        {
            var info = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = NativeConstants.JobObjectLimitKillOnJobClose,
                },
            };

            uint infoSize = (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            if (!NativeMethods.SetInformationJobObject(
                jobHandle,
                NativeConstants.JobObjectExtendedLimitInformationClass,
                in info,
                infoSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject(KILL_ON_JOB_CLOSE) failed.");
            }

            return jobHandle;
        }
        catch
        {
            jobHandle.Dispose();
            throw;
        }
    }

    private static unsafe (SafeProcessHandle ProcessHandle, int ProcessId) SpawnChildProcess(
        string executablePath,
        string commandLine,
        string? workingDirectory,
        char[] environmentBlock,
        SafePseudoConsoleHandle pseudoConsole,
        SafeJobObjectHandle? jobObject)
    {
        using var attributeList = ProcThreadAttributeList.CreateForPseudoConsole(pseudoConsole);
        StartupInfoEx startupInfo = CreateStartupInfo(attributeList);

        uint creationFlags = NativeConstants.ExtendedStartupInfoPresent | NativeConstants.CreateUnicodeEnvironment;
        if (jobObject is not null)
        {
            creationFlags |= NativeConstants.CreateSuspended;
        }

        char[] commandBuffer = ConPtyProcessConfig.ToNullTerminatedBuffer(commandLine);
        ProcessInformation processInfo;
        bool created;
        fixed (char* cmdPtr = commandBuffer)
        fixed (char* envPtr = environmentBlock)
        {
            created = NativeMethods.CreateProcess(
                lpApplicationName: null,
                lpCommandLine: cmdPtr,
                lpProcessAttributes: IntPtr.Zero,
                lpThreadAttributes: IntPtr.Zero,
                bInheritHandles: false,
                dwCreationFlags: creationFlags,
                lpEnvironment: envPtr,
                lpCurrentDirectory: workingDirectory,
                lpStartupInfo: ref startupInfo,
                lpProcessInformation: out processInfo);
        }

        if (!created)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateProcess failed for '{executablePath}'.");
        }

        return FinalizeLaunchedProcess(processInfo, jobObject);
    }

    private static StartupInfoEx CreateStartupInfo(ProcThreadAttributeList attributeList)
    {
        return new StartupInfoEx
        {
            StartupInfo = new StartupInfo
            {
                Cb = Marshal.SizeOf<StartupInfoEx>(),
                DwFlags = NativeConstants.StartfUseStdHandles,
            },
            LpAttributeList = attributeList.DangerousGetBuffer(),
        };
    }

    private static (SafeProcessHandle ProcessHandle, int ProcessId) FinalizeLaunchedProcess(
        ProcessInformation processInfo,
        SafeJobObjectHandle? jobObject)
    {
        var processHandle = new SafeProcessHandle(processInfo.HProcess, ownsHandle: true);
        using var threadHandle = new SafeThreadHandle(processInfo.HThread, ownsHandle: true);

        try
        {
            if (jobObject is not null)
            {
                if (!NativeMethods.AssignProcessToJobObject(jobObject, processHandle))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject failed.");
                }

                if (NativeMethods.ResumeThread(threadHandle) == NativeConstants.ResumeThreadFailed)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread failed.");
                }
            }

            return (processHandle, checked((int)processInfo.DwProcessId));
        }
        catch
        {
            NativeMethods.TerminateProcess(processHandle, 1);
            processHandle.Dispose();
            throw;
        }
    }
}
