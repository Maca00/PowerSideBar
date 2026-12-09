using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static PowerSideBar.Interop.NativeMethods;

namespace PowerSideBar.Interop;

/// <summary>
/// Manages AppBar registration, positioning, and lifecycle for the sidebar window.
/// </summary>
internal sealed class AppBarManager
{
    private Window? _window;
    private IntPtr _hWnd;
    private HwndSource? _hwndSource;
    private uint _callbackMessageId;
    private bool _isRegistered;
    private bool _isSettingPosition;
    private bool _clampWindowPos = true;
    private bool _liveResize;
    private bool _keepDesktopIconsVisible;
    private int _currentWidthPx;
    private double _logicalWidthWpf = 50;
    private double _dpiScale = 1.0;
    private RECT _lastAppBarRect;
    private bool _hasLastAppBarRect;
    private ABE _edge = ABE.RIGHT;
    private string _monitorDeviceName = string.Empty;

    public bool IsRegistered => _isRegistered;
    public bool IsDockedLeft => _edge == ABE.LEFT;

    public void SetKeepDesktopIconsVisible(bool keepVisible)
    {
        if (_keepDesktopIconsVisible == keepVisible)
            return;

        _keepDesktopIconsVisible = keepVisible;
        if (!_isRegistered || _window == null)
        {
            _hasLastAppBarRect = false;
            return;
        }

        var window = _window;
        var widthPx = _currentWidthPx;
        var widthWpf = _logicalWidthWpf;
        var dpiScale = _dpiScale;
        var dockLeft = IsDockedLeft;
        var keepFloating = !_clampWindowPos;

        Unregister();
        Register(window, widthPx, widthWpf, dpiScale, dockLeft);
        if (keepFloating)
            SetOverlayFloating(true);
    }

    /// <summary>
    /// Raised after AppBar repositions the window (e.g. on POSCHANGED notification).
    /// </summary>
    public event Action? PositionChanged;

    /// <summary>
    /// Win32 device name of the target monitor; empty = primary.
    /// Returns true when the value changed (caller should relocate the AppBar).
    /// </summary>
    public bool SetMonitorDeviceName(string? deviceName)
    {
        var name = deviceName?.Trim() ?? string.Empty;
        if (string.Equals(_monitorDeviceName, name, StringComparison.OrdinalIgnoreCase))
            return false;

        _monitorDeviceName = name;
        _hasLastAppBarRect = false;
        return true;
    }

    /// <summary>
    /// Unregisters then registers again so the shell releases the previous monitor's strip.
    /// </summary>
    public void Reregister(Window window, int widthPx, double widthWpf, double dpiScale, bool dockLeft = false)
    {
        if (_isRegistered)
            Unregister();
        Register(window, widthPx, widthWpf, dpiScale, dockLeft);
    }

    public void Register(Window window, int widthPx, bool dockLeft = false) =>
        Register(window, widthPx, widthPx, 1.0, dockLeft);

    public void Register(Window window, int widthPx, double widthWpf, double dpiScale, bool dockLeft = false)
    {
        _edge = dockLeft ? ABE.LEFT : ABE.RIGHT;

        if (_isRegistered)
        {
            SetPosition(widthPx, widthWpf, dpiScale);
            return;
        }

        _window = window;
        _currentWidthPx = widthPx;
        _logicalWidthWpf = Math.Max(1, widthWpf);
        _dpiScale = dpiScale > 0 ? dpiScale : 1.0;
        _hasLastAppBarRect = false;

        var helper = new WindowInteropHelper(window);
        _hWnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hWnd);
        _hwndSource?.AddHook(WndProc);

        _callbackMessageId = RegisterWindowMessage("PowerSideBar_AppBarMsg");

        var abd = NewAppBarData();
        abd.uCallbackMessage = _callbackMessageId;
        SHAppBarMessage(ABM.NEW, ref abd);
        _isRegistered = true;

        SetPosition(widthPx, widthWpf, dpiScale);
    }

    public void InvalidatePlacement()
    {
        _hasLastAppBarRect = false;
    }

    /// <summary>
    /// How many physical pixels the shell work area is inset from the dock edge
    /// (should match the reserved AppBar thickness).
    /// </summary>
    public int GetWorkAreaInsetPx()
    {
        var info = MonitorHelper.Resolve(_monitorDeviceName);
        if (_edge == ABE.LEFT)
            return Math.Max(0, info.WorkArea.Left - info.Bounds.Left);
        return Math.Max(0, info.Bounds.Right - info.WorkArea.Right);
    }

    /// <summary>
    /// When true, HWND may float outside the reserved AppBar strip (overlay panel).
    /// </summary>
    public void SetOverlayFloating(bool floating) => _clampWindowPos = !floating;

    /// <summary>
    /// While the user drags the resize grip: let the HWND float freely and ignore shell
    /// repositions. The caller commits the reservation once, on release — re-reserving on
    /// every mouse move made Explorer re-layout the whole desktop each time (flicker).
    /// </summary>
    public void SetLiveResize(bool active) => _liveResize = active;

    /// <summary>
    /// Visible HWND rect for the target monitor (work-area clipped vertically).
    /// </summary>
    public RECT GetProposedRect(int widthPx)
    {
        var info = MonitorHelper.Resolve(_monitorDeviceName);
        var monitor = info.Bounds;
        var shell = BuildEdgeRect(monitor, Math.Max(1, widthPx), monitor.Top, monitor.Bottom);
        return ClipToWorkArea(shell, info.WorkArea);
    }

    public bool HwndMatchesRect(RECT expected, int tolerancePx = 3)
    {
        if (_hWnd == IntPtr.Zero)
            return false;

        if (!GetWindowRect(_hWnd, out var actual))
            return false;

        return Math.Abs(actual.Left - expected.Left) <= tolerancePx &&
               Math.Abs(actual.Top - expected.Top) <= tolerancePx &&
               Math.Abs(actual.Right - expected.Right) <= tolerancePx &&
               Math.Abs(actual.Bottom - expected.Bottom) <= tolerancePx;
    }

    public void SetPosition(int widthPx) =>
        ReapplyStoredPosition(widthPx);

    /// <summary>
    /// Recompute thickness from the last placement DPI (window scale used by
    /// SnapPlacementLikeClick), not the monitor DPI — those can disagree at 125%
    /// and would reregister the AppBar at the wrong width on ABN_POSCHANGED.
    /// </summary>
    private int ResolveWidthPx(int fallbackPx)
    {
        var dpi = _dpiScale >= 0.25 ? _dpiScale : MonitorHelper.GetDpiScale(_monitorDeviceName);
        if (dpi < 0.25 || _logicalWidthWpf < 1)
            return Math.Max(1, fallbackPx);

        return Math.Max(1, (int)Math.Round(_logicalWidthWpf * dpi, MidpointRounding.AwayFromZero));
    }

    private void ReapplyStoredPosition(int? widthPxOverride = null)
    {
        var dpi = _dpiScale >= 0.25 ? _dpiScale : MonitorHelper.GetDpiScale(_monitorDeviceName);
        if (dpi < 0.25)
            dpi = 1.0;

        var widthPx = widthPxOverride is int w && w > 0
            ? ResolveWidthPx(w)
            : ResolveWidthPx(_currentWidthPx);

        SetPosition(widthPx, _logicalWidthWpf, dpi);
    }

    /// <summary>
    /// Sets the AppBar position and reserves screen space.
    /// <paramref name="widthPx"/> is the thickness asked of the shell (SETPOS).
    /// <paramref name="hwndWidthPx"/> overrides the visible HWND width when the shell
    /// needs a compensated ask (DPI quirks) but the window must stay at the real size.
    /// </summary>
    public void SetPosition(int widthPx, double widthWpf, double dpiScale, int? hwndWidthPx = null)
    {
        if (!_isRegistered || _window == null || _isSettingPosition)
            return;

        widthPx = Math.Max(1, widthPx);
        dpiScale = dpiScale > 0 ? dpiScale : 1.0;
        widthWpf = Math.Max(1, widthWpf);
        var visualPx = Math.Max(1, hwndWidthPx ?? widthPx);

        // Width change on an existing AppBar: drop and recreate so Explorer releases the
        // previous strip before applying the new thickness (push expand/collapse).
        if (_currentWidthPx > 0 && _currentWidthPx != visualPx)
        {
            var window = _window;
            var dockLeft = IsDockedLeft;
            var keepFloating = !_clampWindowPos;
            Unregister();
            Register(window, visualPx, widthWpf, dpiScale, dockLeft);
            if (keepFloating)
                SetOverlayFloating(true);
            // If shell ask differs from visual (compensation), apply it now.
            if (widthPx != visualPx)
                SetPosition(widthPx, widthWpf, dpiScale, visualPx);
            return;
        }

        _isSettingPosition = true;
        _currentWidthPx = visualPx;
        _logicalWidthWpf = widthWpf;
        _dpiScale = dpiScale;
        var changed = false;

        try
        {
            var info = MonitorHelper.Resolve(_monitorDeviceName);
            var monitor = info.Bounds;
            // Full monitor edge — never rcWork height — for QUERYPOS/SETPOS.
            var shellRect = BuildEdgeRect(monitor, widthPx, monitor.Top, monitor.Bottom);

            var abd = NewAppBarData();
            abd.uEdge = _edge;
            abd.rc = shellRect;

            SHAppBarMessage(ABM.QUERYPOS, ref abd);

            // Keep the edge chosen by Explorer while restoring the requested width and full height.
            var queriedRect = abd.rc;
            if (_edge == ABE.LEFT)
            {
                queriedRect.Right = queriedRect.Left + widthPx;
                queriedRect.Top = monitor.Top;
                queriedRect.Bottom = monitor.Bottom;
            }
            else
            {
                queriedRect.Left = queriedRect.Right - widthPx;
                queriedRect.Top = monitor.Top;
                queriedRect.Bottom = monitor.Bottom;
            }
            abd.rc = queriedRect;

            if (!_keepDesktopIconsVisible)
                SHAppBarMessage(ABM.SETPOS, ref abd);

            var hwndShell = BuildEdgeRect(monitor, visualPx, monitor.Top, monitor.Bottom);
            var hwndRect = ClipToWorkArea(hwndShell, info.WorkArea);
            if (_hasLastAppBarRect &&
                _lastAppBarRect.Left == hwndRect.Left &&
                _lastAppBarRect.Top == hwndRect.Top &&
                _lastAppBarRect.Right == hwndRect.Right &&
                _lastAppBarRect.Bottom == hwndRect.Bottom &&
                widthPx == visualPx)
            {
                ApplyWindowRect(hwndRect);
                return;
            }

            // Refresh work area after reservation so vertical HWND clip matches Explorer.
            info = MonitorHelper.Resolve(_monitorDeviceName);
            hwndRect = ClipToWorkArea(hwndShell, info.WorkArea);
            _lastAppBarRect = hwndRect;
            _hasLastAppBarRect = true;

            ApplyWindowRect(hwndRect);
            changed = true;
        }
        finally
        {
            try
            {
                if (changed)
                    PositionChanged?.Invoke();
            }
            finally
            {
                _isSettingPosition = false;
            }
        }
    }

    private static RECT ClipToWorkArea(RECT shellRect, RECT workArea)
    {
        var top = Math.Max(shellRect.Top, workArea.Top);
        var bottom = Math.Min(shellRect.Bottom, workArea.Bottom);
        if (bottom <= top)
            return shellRect;

        return new RECT
        {
            Left = shellRect.Left,
            Top = top,
            Right = shellRect.Right,
            Bottom = bottom,
        };
    }

    private RECT BuildEdgeRect(RECT monitor, int widthPx, int top, int bottom)
    {
        if (_edge == ABE.LEFT)
        {
            return new RECT
            {
                Left = monitor.Left,
                Top = top,
                Right = monitor.Left + widthPx,
                Bottom = bottom,
            };
        }

        return new RECT
        {
            Left = monitor.Right - widthPx,
            Top = top,
            Right = monitor.Right,
            Bottom = bottom,
        };
    }

    private void ApplyWindowRect(RECT rc)
    {
        if (_hWnd == IntPtr.Zero)
            return;

        SetWindowPos(_hWnd, IntPtr.Zero,
            rc.Left, rc.Top,
            rc.Right - rc.Left, rc.Bottom - rc.Top,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public void Unregister()
    {
        if (!_isRegistered)
            return;

        var abd = NewAppBarData();
        SHAppBarMessage(ABM.REMOVE, ref abd);
        _isRegistered = false;
        _hasLastAppBarRect = false;
        _currentWidthPx = 0;

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _window = null;
        _hWnd = IntPtr.Zero;
        _callbackMessageId = 0;
        _clampWindowPos = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)_callbackMessageId)
        {
            var notification = (ABN)unchecked((uint)(long)wParam);
            switch (notification)
            {
                case ABN.POSCHANGED:
                    if (!_isSettingPosition && !_liveResize)
                        ReapplyStoredPosition();
                    handled = true;
                    break;

                case ABN.FULLSCREENAPP:
                    if (_window != null)
                    {
                        bool fullScreen = (long)lParam != 0;
                        _window.Topmost = !fullScreen;
                        if (!fullScreen && !_isSettingPosition && !_liveResize)
                            ReapplyStoredPosition();
                    }
                    handled = true;
                    break;
            }
        }
        else if (msg == WM_ACTIVATE)
        {
            if (_isRegistered)
            {
                var abd = NewAppBarData();
                SHAppBarMessage(ABM.ACTIVATE, ref abd);
            }
        }
        else if (msg == WM_WINDOWPOSCHANGING)
        {
            if (_isRegistered && _hasLastAppBarRect && _clampWindowPos && !_liveResize &&
                !_isSettingPosition && lParam != IntPtr.Zero)
            {
                var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                var w = _lastAppBarRect.Right - _lastAppBarRect.Left;
                var h = _lastAppBarRect.Bottom - _lastAppBarRect.Top;
                if (w > 0 && h > 0)
                {
                    wp.x = _lastAppBarRect.Left;
                    wp.y = _lastAppBarRect.Top;
                    wp.cx = w;
                    wp.cy = h;
                    wp.flags &= ~(SWP_NOSIZE | SWP_NOMOVE);
                    Marshal.StructureToPtr(wp, lParam, fDeleteOld: false);
                }
            }
        }
        else if (msg == WM_WINDOWPOSCHANGED)
        {
            if (_isRegistered && !_isSettingPosition)
            {
                var abd = NewAppBarData();
                SHAppBarMessage(ABM.WINDOWPOSCHANGED, ref abd);
            }
        }

        return IntPtr.Zero;
    }

    private APPBARDATA NewAppBarData()
    {
        return new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = _hWnd,
        };
    }

    public void RefreshPosition() => ReapplyStoredPosition();

    public void SetDockLeft(bool dockLeft)
    {
        var edge = dockLeft ? ABE.LEFT : ABE.RIGHT;
        if (_edge == edge)
            return;

        _edge = edge;
        _hasLastAppBarRect = false;
        if (_isRegistered)
            ReapplyStoredPosition();
    }

    public void SyncWindowToAppBar()
    {
        if (!_isRegistered || !_hasLastAppBarRect || _hWnd == IntPtr.Zero || _isSettingPosition)
            return;

        _isSettingPosition = true;
        try
        {
            ApplyWindowRect(_lastAppBarRect);
        }
        finally
        {
            _isSettingPosition = false;
        }
    }
}
