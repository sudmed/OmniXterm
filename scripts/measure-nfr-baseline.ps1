param(
    [string]$ExePath = "",
    [int]$WarmupSeconds = 3,
    [int]$StartupTimeoutMs = 15000,
    [string]$OutputJson = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path (Get-Location).Path "e2e-run\OmniXterm.exe"
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "Target executable not found at '$ExePath'."
}

$jobHelperSource = @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OmniXterm.Scripts
{
    public sealed class Win32KillOnCloseJob : IDisposable
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        private IntPtr _jobHandle;

        public Win32KillOnCloseJob()
        {
            _jobHandle = CreateJobObjectW(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObjectW failed.");
            }

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            int length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ptr, (uint)length))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject failed.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public void AssignProcess(IntPtr processHandle)
        {
            if (_jobHandle == IntPtr.Zero)
            {
                throw new ObjectDisposedException(nameof(Win32KillOnCloseJob));
            }

            if (!AssignProcessToJobObject(_jobHandle, processHandle))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject failed.");
            }
        }

        public void Dispose()
        {
            if (_jobHandle != IntPtr.Zero)
            {
                CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
"@

if (-not ("OmniXterm.Scripts.Win32KillOnCloseJob" -as [type])) {
    Add-Type -TypeDefinition $jobHelperSource -Language CSharp
}

$job = New-Object OmniXterm.Scripts.Win32KillOnCloseJob
$process = $null
try {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = (Resolve-Path -LiteralPath $ExePath).Path
    $psi.WorkingDirectory = Split-Path -Parent $psi.FileName
    $psi.UseShellExecute = $false

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $process = [System.Diagnostics.Process]::Start($psi)
    if ($null -eq $process) {
        throw "Failed to launch '$($psi.FileName)'."
    }

    $job.AssignProcess($process.Handle)

    $deadline = [DateTime]::UtcNow.AddMilliseconds($StartupTimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        $process.Refresh()
        if ($process.HasExited) {
            throw "Process exited prematurely with code $($process.ExitCode) before main window appeared."
        }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
        Start-Sleep -Milliseconds 25
    }

    $sw.Stop()
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw "Timed out waiting for MainWindowHandle after ${StartupTimeoutMs} ms."
    }

    if ($WarmupSeconds -gt 0) {
        Start-Sleep -Seconds $WarmupSeconds
    }

    $process.Refresh()
    $metrics = [ordered]@{
        timestamp_utc        = [DateTime]::UtcNow.ToString("o")
        executable           = $psi.FileName
        cold_start_ms        = [math]::Round($sw.Elapsed.TotalMilliseconds, 2)
        working_set_mb       = [math]::Round($process.WorkingSet64 / 1MB, 2)
        private_memory_mb    = [math]::Round($process.PrivateMemorySize64 / 1MB, 2)
        handle_count         = $process.HandleCount
        thread_count         = $process.Threads.Count
        cleanup_mechanism    = "Win32JobObject(JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE)"
    }

    $json = $metrics | ConvertTo-Json -Depth 4
    Write-Output $json

    if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
        [System.IO.File]::WriteAllText($OutputJson, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))
    }
}
finally {
    if ($null -ne $process) {
        try {
            if (-not $process.HasExited) {
                $null = $process.CloseMainWindow()
                $null = $process.WaitForExit(3000)
            }
        }
        finally {
            $process.Dispose()
        }
    }

    # Closing the Win32 Job Object terminates any remaining child processes in the tree.
    $job.Dispose()
}
