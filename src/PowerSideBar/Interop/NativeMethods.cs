using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerSideBar.Interop;

/// <summary>
/// P/Invoke declarations for Win32 AppBar API.
/// </summary>
internal static class NativeMethods
{
    [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern uint SHAppBarMessage(ABM dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern uint RegisterWindowMessage(string msg);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, out POINT buffer, UIntPtr size, out UIntPtr bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public static bool AreDesktopIconsVisible()
    {
        var foundIconView = false;
        var allIconViewsVisible = true;
        EnumWindows((topLevelWindow, _) =>
        {
            var desktopView = FindWindowEx(topLevelWindow, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (desktopView == IntPtr.Zero)
                return true;

            var iconView = FindWindowEx(desktopView, IntPtr.Zero, "SysListView32", "FolderView");
            if (iconView != IntPtr.Zero)
            {
                foundIconView = true;
                allIconViewsVisible &= IsWindowVisible(desktopView) && IsWindowVisible(iconView);
            }

            return true;
        }, IntPtr.Zero);

        return foundIconView && allIconViewsVisible;
    }

    public static int MoveDesktopIconsOutsideRect(RECT obstruction, RECT workArea, bool dockLeft)
    {
        var movedCount = 0;
        EnumWindows((topLevelWindow, _) =>
        {
            var desktopView = FindWindowEx(topLevelWindow, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (desktopView == IntPtr.Zero)
                return true;

            var iconView = FindWindowEx(desktopView, IntPtr.Zero, "SysListView32", "FolderView");
            if (iconView != IntPtr.Zero && IsWindowVisible(iconView))
                movedCount += MoveOverlappingIcons(iconView, obstruction, workArea, dockLeft);

            return true;
        }, IntPtr.Zero);
        return movedCount;
    }

    private static int MoveOverlappingIcons(IntPtr iconView, RECT obstruction, RECT workArea, bool dockLeft)
    {
        const uint ProcessVmOperation = 0x0008;
        const uint ProcessVmRead = 0x0010;
        const uint MemCommitReserve = 0x3000;
        const uint MemRelease = 0x8000;
        const uint PageReadWrite = 0x04;
        const uint LvmGetItemCount = 0x1004;
        const uint LvmGetItemPosition = 0x1010;
        const uint LvmSetItemPosition = 0x100F;
        const uint LvmGetItemSpacing = 0x1033;

        if (!GetWindowRect(iconView, out var viewRect) || !Intersects(viewRect, workArea))
            return 0;

        var clientOrigin = new POINT();
        if (!ClientToScreen(iconView, ref clientOrigin) || !GetClientRect(iconView, out var clientRect))
            return 0;

        var processIdResult = GetWindowThreadProcessId(iconView, out var processId);
        if (processIdResult == 0)
            return 0;

        var process = OpenProcess(ProcessVmOperation | ProcessVmRead, false, processId);
        if (process == IntPtr.Zero)
        {
            Debug.WriteLine($"Could not open Explorer process for desktop icon layout: {Marshal.GetLastWin32Error()}");
            return 0;
        }

        try
        {
            var remotePoint = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)Marshal.SizeOf<POINT>(), MemCommitReserve, PageReadWrite);
            if (remotePoint == IntPtr.Zero)
            {
                Debug.WriteLine($"Could not allocate Explorer memory for desktop icon layout: {Marshal.GetLastWin32Error()}");
                return 0;
            }

            try
            {
                var itemCount = SendMessage(iconView, LvmGetItemCount, IntPtr.Zero, IntPtr.Zero).ToInt32();
                var packedSpacing = SendMessage(iconView, LvmGetItemSpacing, IntPtr.Zero, IntPtr.Zero).ToInt32();
                var cellWidth = packedSpacing & 0xFFFF;
                var cellHeight = (packedSpacing >> 16) & 0xFFFF;
                if (itemCount <= 0 || cellWidth <= 0 || cellHeight <= 0)
                    return 0;

                var blocked = new RECT
                {
                    Left = obstruction.Left - clientOrigin.X,
                    Top = obstruction.Top - clientOrigin.Y,
                    Right = obstruction.Right - clientOrigin.X,
                    Bottom = obstruction.Bottom - clientOrigin.Y,
                };
                var allowed = new RECT
                {
                    Left = Math.Max(clientRect.Left, workArea.Left - clientOrigin.X),
                    Top = Math.Max(clientRect.Top, workArea.Top - clientOrigin.Y),
                    Right = Math.Min(clientRect.Right, workArea.Right - clientOrigin.X),
                    Bottom = Math.Min(clientRect.Bottom, workArea.Bottom - clientOrigin.Y),
                };
                if (allowed.Right <= allowed.Left || allowed.Bottom <= allowed.Top)
                    return 0;

                var icons = new List<(int Index, POINT Position)>(itemCount);
                for (var index = 0; index < itemCount; index++)
                {
                    var result = SendMessage(iconView, LvmGetItemPosition, (IntPtr)index, remotePoint);
                    if (result == IntPtr.Zero ||
                        !ReadProcessMemory(process, remotePoint, out var position, (UIntPtr)Marshal.SizeOf<POINT>(), out var bytesRead) ||
                        bytesRead.ToUInt64() < (ulong)Marshal.SizeOf<POINT>())
                        continue;
                    icons.Add((index, position));
                }

                var occupied = new HashSet<(int X, int Y)>();
                var toMove = new List<(int Index, POINT Position)>();
                foreach (var icon in icons)
                {
                    var iconRect = new RECT
                    {
                        Left = icon.Position.X,
                        Top = icon.Position.Y,
                        Right = icon.Position.X + cellWidth,
                        Bottom = icon.Position.Y + cellHeight,
                    };
                    if (Intersects(iconRect, blocked))
                        toMove.Add(icon);
                    else
                        occupied.Add((GetGridIndex(icon.Position.X, cellWidth), GetGridIndex(icon.Position.Y, cellHeight)));
                }

                var minColumn = (int)Math.Ceiling(allowed.Left / (double)cellWidth);
                var maxColumn = (allowed.Right - cellWidth) / cellWidth;
                var minRow = (int)Math.Ceiling(allowed.Top / (double)cellHeight);
                var maxRow = (allowed.Bottom - cellHeight) / cellHeight;
                var moved = 0;

                foreach (var icon in toMove)
                {
                    var currentColumn = GetGridIndex(icon.Position.X, cellWidth);
                    var currentRow = GetGridIndex(icon.Position.Y, cellHeight);
                    var placed = false;

                    for (var rowDistance = 0; rowDistance <= Math.Max(currentRow - minRow, maxRow - currentRow) && !placed; rowDistance++)
                    {
                        var rows = rowDistance == 0
                            ? new[] { currentRow }
                            : dockLeft
                                ? new[] { currentRow - rowDistance, currentRow + rowDistance }
                                : new[] { currentRow + rowDistance, currentRow - rowDistance };

                        foreach (var row in rows)
                        {
                            if (row < minRow || row > maxRow)
                                continue;

                            for (var columnDistance = 1; columnDistance <= maxColumn - minColumn + 1; columnDistance++)
                            {
                                var column = dockLeft
                                    ? currentColumn + columnDistance
                                    : currentColumn - columnDistance;
                                if (column < minColumn || column > maxColumn)
                                {
                                    column = dockLeft
                                        ? currentColumn - columnDistance
                                        : currentColumn + columnDistance;
                                }
                                if (column < minColumn || column > maxColumn)
                                    continue;

                                var x = column * cellWidth;
                                var y = row * cellHeight;
                                var candidate = new RECT { Left = x, Top = y, Right = x + cellWidth, Bottom = y + cellHeight };
                                if (Intersects(candidate, blocked) || occupied.Contains((column, row)))
                                    continue;

                                var packedPosition = unchecked((int)(((y & 0xFFFF) << 16) | (x & 0xFFFF)));
                                var moveResult = SendMessage(iconView, LvmSetItemPosition, (IntPtr)icon.Index, (IntPtr)packedPosition);
                                if (moveResult == IntPtr.Zero)
                                    continue;

                                occupied.Add((column, row));
                                moved++;
                                placed = true;
                                break;
                            }

                            if (placed)
                                break;
                        }
                    }

                    if (!placed)
                        Debug.WriteLine("No free desktop icon cell was found outside the sidebar.");
                }

                return moved;
            }
            finally
            {
                VirtualFreeEx(process, remotePoint, UIntPtr.Zero, MemRelease);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static int GetGridIndex(int position, int spacing) =>
        (int)Math.Round(position / (double)spacing, MidpointRounding.AwayFromZero);

    private static bool Intersects(RECT first, RECT second) =>
        first.Left < second.Right && first.Right > second.Left &&
        first.Top < second.Bottom && first.Bottom > second.Top;

    public static void EnsureDesktopIconsVisible()
    {
        EnumWindows((topLevelWindow, _) =>
        {
            var desktopView = FindWindowEx(topLevelWindow, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (desktopView == IntPtr.Zero)
                return true;

            ShowWindow(desktopView, 5);
            var iconView = FindWindowEx(desktopView, IntPtr.Zero, "SysListView32", "FolderView");
            if (iconView != IntPtr.Zero)
            {
                ShowWindow(iconView, 5);
                SetWindowPos(iconView, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            return true;
        }, IntPtr.Zero);
    }

    public const int WM_ACTIVATE = 0x0006;
    public const int WM_WINDOWPOSCHANGED = 0x0047;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_DPICHANGED = 0x02E0;

    public enum ABM : uint
    {
        NEW = 0x00,
        REMOVE = 0x01,
        QUERYPOS = 0x02,
        SETPOS = 0x03,
        GETSTATE = 0x04,
        GETTASKBARPOS = 0x05,
        ACTIVATE = 0x06,
        GETAUTOHIDEBAR = 0x07,
        SETAUTOHIDEBAR = 0x08,
        WINDOWPOSCHANGED = 0x09,
        SETSTATE = 0x0A,
    }

    public enum ABE : uint
    {
        LEFT = 0,
        TOP = 1,
        RIGHT = 2,
        BOTTOM = 3,
    }

    public enum ABN : uint
    {
        STATECHANGE = 0x00,
        POSCHANGED = 0x01,
        FULLSCREENAPP = 0x02,
        WINDOWARRANGE = 0x03,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public ABE uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    public const int CCHDEVICENAME = 32;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)]
        public string szDevice;
    }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    // Extended window styles (hide from Alt+Tab) — 64-bit safe
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    public enum MonitorDpiType
    {
        Effective = 0,
        Angular = 1,
        Raw = 2,
    }

    [DllImport("Shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr hmonitor, MonitorDpiType dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (IntPtr)(-4);

    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    // Mouse hook
    public const int WH_MOUSE_LL = 14;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_MBUTTONDOWN = 0x0207;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, 
        IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public System.Drawing.Point pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOCOPYBITS = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }
    public const uint MONITOR_DEFAULTTONULL = 0x00000000;
    public const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const uint MONITORINFOF_PRIMARY = 0x00000001;
}
