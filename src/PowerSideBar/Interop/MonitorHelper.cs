using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using static PowerSideBar.Interop.NativeMethods;

namespace PowerSideBar.Interop;

/// <summary>
/// Win32 monitor enumeration and resolution by device name.
/// </summary>
internal static class MonitorHelper
{
    public sealed class MonitorInfo
    {
        public required string DeviceName { get; init; }
        public RECT Bounds { get; init; }
        public RECT WorkArea { get; init; }
        public bool IsPrimary { get; init; }
        public IntPtr Handle { get; init; }
    }

    /// <summary>
    /// Lists all connected monitors (order matches EnumDisplayMonitors).
    /// </summary>
    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = TryGetInfo(hMonitor);
                if (info != null)
                    list.Add(info);
                return true;
            },
            IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// Resolves a monitor by device name. Empty/null or missing → primary.
    /// </summary>
    public static MonitorInfo Resolve(string? deviceName)
    {
        var monitors = GetMonitors();
        if (monitors.Count == 0)
            return CreatePrimaryFallback();

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            foreach (var m in monitors)
            {
                if (string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
        }

        foreach (var m in monitors)
        {
            if (m.IsPrimary)
                return m;
        }

        return monitors[0];
    }

    /// <summary>
    /// Effective DPI scale (96dpi = 1.0) for the resolved monitor.
    /// </summary>
    public static double GetDpiScale(string? deviceName)
    {
        var info = Resolve(deviceName);
        if (info.Handle != IntPtr.Zero &&
            GetDpiForMonitor(info.Handle, MonitorDpiType.Effective, out var dpiX, out _) == 0 &&
            dpiX > 0)
        {
            return dpiX / 96.0;
        }

        return 1.0;
    }

    public static bool Exists(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return true;

        foreach (var m in GetMonitors())
        {
            if (string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static MonitorInfo? TryGetInfo(IntPtr hMonitor)
    {
        var ex = new MONITORINFOEX
        {
            cbSize = Marshal.SizeOf<MONITORINFOEX>(),
            szDevice = string.Empty,
        };

        if (!GetMonitorInfo(hMonitor, ref ex))
            return null;

        return new MonitorInfo
        {
            DeviceName = ex.szDevice ?? string.Empty,
            Bounds = ex.rcMonitor,
            WorkArea = ex.rcWork,
            IsPrimary = (ex.dwFlags & MONITORINFOF_PRIMARY) != 0,
            Handle = hMonitor,
        };
    }

    private static MonitorInfo CreatePrimaryFallback()
    {
        var monitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        if (monitor != IntPtr.Zero)
        {
            var info = TryGetInfo(monitor);
            if (info != null)
                return info;
        }

        var bounds = new RECT
        {
            Left = 0,
            Top = 0,
            Right = (int)SystemParameters.PrimaryScreenWidth,
            Bottom = (int)SystemParameters.PrimaryScreenHeight,
        };

        return new MonitorInfo
        {
            DeviceName = string.Empty,
            Bounds = bounds,
            WorkArea = bounds,
            IsPrimary = true,
            Handle = IntPtr.Zero,
        };
    }
}
