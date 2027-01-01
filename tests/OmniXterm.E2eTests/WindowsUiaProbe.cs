using System.Runtime.InteropServices;

namespace OmniXterm.E2eTests;

internal sealed record UiaTerminalElementSnapshot(
    string AutomationId,
    string Name,
    string ClassName,
    int ControlTypeId,
    bool IsEnabled,
    bool SupportsValuePattern,
    bool ValueIsReadOnly,
    string? ValueText);

internal static class WindowsUiaProbe
{
    public const int DocumentControlTypeId = 50030;
    private const int ValuePatternId = 10002;
    private const int MaxVisitedElements = 1024;
    private static readonly Guid ClsidCuiAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    public static UiaTerminalElementSnapshot? TryFindTerminalControl(
        nint windowHandle,
        string targetAutomationId = "TerminalControl")
    {
        UiaTerminalElementSnapshot? result = null;
        Exception? failure = null;

        var mtaThread = new Thread(() =>
        {
            try
            {
                result = FindTerminalControlCore(windowHandle, targetAutomationId);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "WindowsUiaProbe-MTA",
        };
        mtaThread.SetApartmentState(ApartmentState.MTA);
        mtaThread.Start();
        mtaThread.Join();

        if (failure is not null)
        {
            throw new InvalidOperationException("Windows UI Automation inspection failed.", failure);
        }

        return result;
    }

    private static UiaTerminalElementSnapshot? FindTerminalControlCore(
        nint windowHandle,
        string targetAutomationId)
    {
        Type? uiaType = Type.GetTypeFromCLSID(ClsidCuiAutomation);
        if (uiaType is null)
        {
            return null;
        }

        object? rawUia = Activator.CreateInstance(uiaType);
        if (rawUia is not IUIAutomation automation)
        {
            return null;
        }

        IUIAutomationElement? root = null;
        IUIAutomationTreeWalker? walker = null;
        try
        {
            if (automation.ElementFromHandle(windowHandle, out root) != 0 || root is null)
            {
                return null;
            }

            if (automation.GetControlViewWalker(out walker) != 0 || walker is null)
            {
                return null;
            }

            return SearchTree(walker, root, targetAutomationId);
        }
        finally
        {
            ReleaseIfCom(walker);
            ReleaseIfCom(root);
            ReleaseIfCom(automation);
        }
    }

    private static UiaTerminalElementSnapshot? SearchTree(
        IUIAutomationTreeWalker walker,
        IUIAutomationElement root,
        string targetAutomationId)
    {
        var queue = new Queue<IUIAutomationElement>();
        queue.Enqueue(root);
        int visited = 0;

        try
        {
            while (queue.Count > 0 && visited < MaxVisitedElements)
            {
                IUIAutomationElement current = queue.Dequeue();
                visited++;

                try
                {
                    UiaTerminalElementSnapshot? matched = TryMatchElement(current, targetAutomationId);
                    if (matched is not null)
                    {
                        return matched;
                    }

                    EnqueueChildren(walker, current, queue);
                }
                finally
                {
                    if (!ReferenceEquals(current, root))
                    {
                        ReleaseIfCom(current);
                    }
                }
            }
        }
        finally
        {
            while (queue.Count > 0)
            {
                IUIAutomationElement remaining = queue.Dequeue();
                if (!ReferenceEquals(remaining, root))
                {
                    ReleaseIfCom(remaining);
                }
            }
        }

        return null;
    }

    private static void EnqueueChildren(
        IUIAutomationTreeWalker walker,
        IUIAutomationElement parent,
        Queue<IUIAutomationElement> queue)
    {
        if (walker.GetFirstChildElement(parent, out IUIAutomationElement? child) != 0 || child is null)
        {
            return;
        }

        while (child is not null)
        {
            queue.Enqueue(child);
            if (walker.GetNextSiblingElement(child, out IUIAutomationElement? next) != 0)
            {
                break;
            }

            child = next;
        }
    }

    private static UiaTerminalElementSnapshot? TryMatchElement(
        IUIAutomationElement element,
        string targetAutomationId)
    {
        _ = element.GetCurrentAutomationId(out string? automationId);
        _ = element.GetCurrentClassName(out string? className);
        _ = element.GetCurrentControlType(out int controlTypeId);

        bool idMatch = string.Equals(automationId, targetAutomationId, StringComparison.Ordinal);
        bool classMatch = string.Equals(className, "TerminalControl", StringComparison.Ordinal);
        if (!idMatch && !classMatch)
        {
            return null;
        }

        _ = element.GetCurrentName(out string? name);
        _ = element.GetCurrentIsEnabled(out int isEnabled);

        bool supportsValue = false;
        bool isReadOnly = true;
        string? valueText = null;

        if (element.GetCurrentPattern(ValuePatternId, out object? rawPattern) == 0 &&
            rawPattern is IUIAutomationValuePattern valuePattern)
        {
            try
            {
                supportsValue = true;
                _ = valuePattern.GetCurrentIsReadOnly(out int readOnlyFlag);
                isReadOnly = readOnlyFlag != 0;
                _ = valuePattern.GetCurrentValue(out valueText);
            }
            finally
            {
                ReleaseIfCom(valuePattern);
            }
        }

        return new UiaTerminalElementSnapshot(
            automationId ?? string.Empty,
            name ?? string.Empty,
            className ?? string.Empty,
            controlTypeId,
            isEnabled != 0,
            supportsValue,
            isReadOnly,
            valueText);
    }

    private static void ReleaseIfCom(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            _ = Marshal.ReleaseComObject(instance);
        }
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(nint el1, nint el2, out int areSame);
        [PreserveSig] int CompareRuntimeIds(nint runtimeId1, nint runtimeId2, out int areSame);
        [PreserveSig] int GetRootElement(out IUIAutomationElement? root);
        [PreserveSig] int ElementFromHandle(nint hwnd, out IUIAutomationElement? element);
        [PreserveSig] int ElementFromPoint(long pt, out IUIAutomationElement? element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement? element);
        [PreserveSig] int GetRootElementBuildCache(nint cacheRequest, out IUIAutomationElement? root);
        [PreserveSig] int ElementFromHandleBuildCache(nint hwnd, nint cacheRequest, out IUIAutomationElement? element);
        [PreserveSig] int ElementFromPointBuildCache(long pt, nint cacheRequest, out IUIAutomationElement? element);
        [PreserveSig] int GetFocusedElementBuildCache(nint cacheRequest, out IUIAutomationElement? element);
        [PreserveSig] int CreateTreeWalker(nint pCondition, out IUIAutomationTreeWalker? walker);
        [PreserveSig] int GetControlViewWalker(out IUIAutomationTreeWalker? walker);
        [PreserveSig] int GetContentViewWalker(out IUIAutomationTreeWalker? walker);
        [PreserveSig] int GetRawViewWalker(out IUIAutomationTreeWalker? walker);
    }

    [ComImport]
    [Guid("4042c624-389c-4afc-a630-9df854a541fc")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTreeWalker
    {
        [PreserveSig] int GetParentElement(IUIAutomationElement element, out IUIAutomationElement? parent);
        [PreserveSig] int GetFirstChildElement(IUIAutomationElement element, out IUIAutomationElement? first);
        [PreserveSig] int GetLastChildElement(IUIAutomationElement element, out IUIAutomationElement? last);
        [PreserveSig] int GetNextSiblingElement(IUIAutomationElement element, out IUIAutomationElement? next);
        [PreserveSig] int GetPreviousSiblingElement(IUIAutomationElement element, out IUIAutomationElement? previous);
        [PreserveSig] int NormalizeElement(IUIAutomationElement element, out IUIAutomationElement? normalized);
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out nint runtimeId);
        [PreserveSig] int FindFirst(int scope, nint condition, out IUIAutomationElement? found);
        [PreserveSig] int FindAll(int scope, nint condition, out nint found);
        [PreserveSig] int FindFirstBuildCache(int scope, nint condition, nint cacheRequest, out IUIAutomationElement? found);
        [PreserveSig] int FindAllBuildCache(int scope, nint condition, nint cacheRequest, out nint found);
        [PreserveSig] int BuildUpdatedCache(nint cacheRequest, out IUIAutomationElement? updatedElement);
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object? retVal);
        [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, out object? retVal);
        [PreserveSig] int GetCachedPropertyValue(int propertyId, out object? retVal);
        [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, out object? retVal);
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, out nint patternObject);
        [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, out nint patternObject);
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCachedPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCachedParent(out IUIAutomationElement? parent);
        [PreserveSig] int GetCachedChildren(out nint children);
        [PreserveSig] int GetCurrentProcessId(out int retVal);
        [PreserveSig] int GetCurrentControlType(out int retVal);
        [PreserveSig] int GetCurrentLocalizedControlType([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentName([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentAcceleratorKey([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentAccessKey([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentHasKeyboardFocus(out int retVal);
        [PreserveSig] int GetCurrentIsKeyboardFocusable(out int retVal);
        [PreserveSig] int GetCurrentIsEnabled(out int retVal);
        [PreserveSig] int GetCurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentClassName([MarshalAs(UnmanagedType.BStr)] out string? retVal);
    }

    [ComImport]
    [Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationValuePattern
    {
        [PreserveSig] int SetValue([MarshalAs(UnmanagedType.BStr)] string val);
        [PreserveSig] int GetCurrentValue([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int GetCurrentIsReadOnly(out int retVal);
    }
}
