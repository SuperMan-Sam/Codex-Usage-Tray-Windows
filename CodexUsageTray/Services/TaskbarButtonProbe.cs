using System.Runtime.InteropServices;

namespace CodexUsageTray.Services;

/// <param name="Right">Right edge of the right-most button.</param>
/// <param name="GroupLeft">Left edge of the Start/task button group.</param>
/// <param name="WidgetsRight">Right edge of the Widgets button when it sits left of that group.</param>
internal sealed record TaskbarButtons(int Right, int? GroupLeft, int? WidgetsRight);

/// <summary>
/// Finds where the taskbar's own buttons are. On Windows 11 the buttons are XAML inside Shell_TrayWnd and the legacy
/// MSTaskSwWClass/MSTaskListWClass windows keep a stale size, so the real extent is only visible through UI Automation.
/// </summary>
internal static class TaskbarButtonProbe
{
    private const int TreeScopeDescendants = 4;
    private const int ButtonControlType = 50000;
    private static readonly Guid AutomationClassId = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    /// <summary>
    /// The taskbar's buttons outside the notification area, in screen pixels; null when UI Automation is unavailable.
    /// </summary>
    public static TaskbarButtons? Find(IntPtr taskbar)
    {
        IUIAutomation? automation = null;
        IUIAutomationElement? root = null;
        IUIAutomationElementArray? found = null;
        IntPtr condition = IntPtr.Zero;
        try
        {
            automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(AutomationClassId, throwOnError: true)!)!;
            if (automation.ElementFromHandle(taskbar, out root) != 0 || root is null
                || automation.CreateTrueCondition(out condition) != 0
                || root.FindAll(TreeScopeDescendants, condition, out found) != 0 || found is null
                || found.get_Length(out int count) != 0)
            {
                return null;
            }

            int? right = null;
            int? groupLeft = null;
            UiaRect? widgets = null;
            for (int index = 0; index < count; index++)
            {
                if (found.GetElement(index, out IUIAutomationElement? element) != 0 || element is null)
                {
                    continue;
                }

                try
                {
                    // Start, Task View, Widgets, Search and every task button; the tray's own buttons are SystemTray.*.
                    if (element.get_CurrentControlType(out int controlType) != 0 || controlType != ButtonControlType
                        || element.get_CurrentClassName(out string? className) != 0
                        || (className ?? string.Empty).StartsWith("SystemTray.", StringComparison.Ordinal)
                        || element.get_CurrentBoundingRectangle(out UiaRect bounds) != 0 || bounds.Right <= bounds.Left)
                    {
                        continue;
                    }

                    right = Math.Max(right ?? int.MinValue, bounds.Right);
                    if (element.get_CurrentAutomationId(out string? automationId) == 0 && automationId == "WidgetsButton")
                    {
                        widgets = bounds;
                    }
                    else
                    {
                        groupLeft = Math.Min(groupLeft ?? int.MaxValue, bounds.Left);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(element);
                }
            }

            // With centred taskbar icons the Widgets button sits at the far left, before Start.
            int? widgetsRight = widgets is { } w && groupLeft is int left && w.Right <= left ? w.Right : null;
            return right is int r ? new TaskbarButtons(r, groupLeft, widgetsRight) : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or TypeLoadException)
        {
            return null;
        }
        finally
        {
            if (condition != IntPtr.Zero) { Marshal.Release(condition); }
            if (found is not null) { Marshal.ReleaseComObject(found); }
            if (root is not null) { Marshal.ReleaseComObject(root); }
            if (automation is not null) { Marshal.ReleaseComObject(automation); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UiaRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // Only the vtable slots used here are typed; the placeholders keep the remaining slots in UIAutomationClient.h order.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement? element);
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        void CreateTreeWalker();
        void GetControlViewWalker();
        void GetContentViewWalker();
        void GetRawViewWalker();
        void GetRawViewCondition();
        void GetControlViewCondition();
        void GetContentViewCondition();
        void CreateCacheRequest();
        [PreserveSig] int CreateTrueCondition(out IntPtr condition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        [PreserveSig] int FindAll(int scope, IntPtr condition, out IUIAutomationElementArray? found);
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        void GetCurrentPropertyValue();
        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();
        void GetCurrentPattern();
        void GetCachedPattern();
        void GetCachedParent();
        void GetCachedChildren();
        void get_CurrentProcessId();
        [PreserveSig] int get_CurrentControlType(out int controlType);
        void get_CurrentLocalizedControlType();
        void get_CurrentName();
        void get_CurrentAcceleratorKey();
        void get_CurrentAccessKey();
        void get_CurrentHasKeyboardFocus();
        void get_CurrentIsKeyboardFocusable();
        void get_CurrentIsEnabled();
        [PreserveSig] int get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string? automationId);
        [PreserveSig] int get_CurrentClassName([MarshalAs(UnmanagedType.BStr)] out string? className);
        void get_CurrentHelpText();
        void get_CurrentCulture();
        void get_CurrentIsControlElement();
        void get_CurrentIsContentElement();
        void get_CurrentIsPassword();
        void get_CurrentNativeWindowHandle();
        void get_CurrentItemType();
        void get_CurrentIsOffscreen();
        void get_CurrentOrientation();
        void get_CurrentFrameworkId();
        void get_CurrentIsRequiredForForm();
        void get_CurrentItemStatus();
        [PreserveSig] int get_CurrentBoundingRectangle(out UiaRect bounds);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        [PreserveSig] int get_Length(out int length);
        [PreserveSig] int GetElement(int index, out IUIAutomationElement? element);
    }
}
