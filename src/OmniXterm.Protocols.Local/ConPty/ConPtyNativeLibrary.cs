using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OmniXterm.Protocols.Local.ConPty;

internal static unsafe class ConPtyNativeLibrary
{
    private static readonly delegate* unmanaged[Stdcall]<Coord, IntPtr, IntPtr, uint, IntPtr*, int> CreateFn;
    private static readonly delegate* unmanaged[Stdcall]<IntPtr, Coord, int> ResizeFn;
    private static readonly delegate* unmanaged[Stdcall]<IntPtr, void> CloseFn;

    static ConPtyNativeLibrary()
    {
        if (TryLoadBundled(out IntPtr createPtr, out IntPtr resizePtr, out IntPtr closePtr))
        {
            CreateFn = (delegate* unmanaged[Stdcall]<Coord, IntPtr, IntPtr, uint, IntPtr*, int>)createPtr;
            ResizeFn = (delegate* unmanaged[Stdcall]<IntPtr, Coord, int>)resizePtr;
            CloseFn = (delegate* unmanaged[Stdcall]<IntPtr, void>)closePtr;
        }
    }

    internal static bool IsUsingBundledConPty => CreateFn is not null;

    internal static int CreatePseudoConsole(
        Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC)
    {
        ArgumentNullException.ThrowIfNull(hInput);
        ArgumentNullException.ThrowIfNull(hOutput);
        if (CreateFn is null)
        {
            return NativeMethods.CreatePseudoConsoleKernel32(size, hInput, hOutput, dwFlags, out phPC);
        }

        bool inputRef = false, outputRef = false;
        try
        {
            hInput.DangerousAddRef(ref inputRef);
            hOutput.DangerousAddRef(ref outputRef);
            IntPtr handle = IntPtr.Zero;
            int hr = CreateFn(size, hInput.DangerousGetHandle(), hOutput.DangerousGetHandle(), dwFlags, &handle);
            phPC = handle;
            return hr;
        }
        finally
        {
            if (outputRef) { hOutput.DangerousRelease(); }
            if (inputRef) { hInput.DangerousRelease(); }
        }
    }

    internal static int ResizePseudoConsole(SafePseudoConsoleHandle hPC, Coord size)
    {
        ArgumentNullException.ThrowIfNull(hPC);
        if (ResizeFn is null)
        {
            return NativeMethods.ResizePseudoConsoleKernel32(hPC, size);
        }

        bool refAdded = false;
        try
        {
            hPC.DangerousAddRef(ref refAdded);
            return ResizeFn(hPC.DangerousGetHandle(), size);
        }
        finally
        {
            if (refAdded) { hPC.DangerousRelease(); }
        }
    }

    internal static void ClosePseudoConsole(IntPtr hPC)
    {
        if (CloseFn is not null) { CloseFn(hPC); return; }
        NativeMethods.ClosePseudoConsoleKernel32(hPC);
    }

    private static bool TryLoadBundled(out IntPtr createPtr, out IntPtr resizePtr, out IntPtr closePtr)
    {
        createPtr = resizePtr = closePtr = IntPtr.Zero;
        string baseDir = AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathFullyQualified(baseDir)) { return false; }

        string rid = RuntimeInformation.ProcessArchitecture switch
        { Architecture.Arm64 => "win-arm64", Architecture.X86 => "win-x86", _ => "win-x64" };
        return TryLoadFromDirectory(baseDir, out createPtr, out resizePtr, out closePtr)
            || TryLoadFromDirectory(Path.Combine(baseDir, "runtimes", rid, "native"), out createPtr, out resizePtr, out closePtr);
    }

    private static bool TryLoadFromDirectory(
        string directory, out IntPtr createPtr, out IntPtr resizePtr, out IntPtr closePtr)
    {
        createPtr = resizePtr = closePtr = IntPtr.Zero;
        string conPtyPath = Path.Combine(directory, "conpty.dll");
        if (!File.Exists(conPtyPath) || !File.Exists(Path.Combine(directory, "OpenConsole.exe"))) { return false; }

        const DllImportSearchPath searchPath =
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
        if (!NativeLibrary.TryLoad(conPtyPath, typeof(ConPtyNativeLibrary).Assembly, searchPath, out IntPtr module)) { return false; }

        if (NativeLibrary.TryGetExport(module, "CreatePseudoConsole", out createPtr) &&
            NativeLibrary.TryGetExport(module, "ResizePseudoConsole", out resizePtr) &&
            NativeLibrary.TryGetExport(module, "ClosePseudoConsole", out closePtr))
        {
            return true;
        }

        NativeLibrary.Free(module);
        createPtr = resizePtr = closePtr = IntPtr.Zero;
        return false;
    }
}
