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
    private int _currentWidthPx;
    private double _logicalWidthWpf = 50;
    private double _dpiScale = 1.0;
    private RECT _lastAppBarRect;
    private bool _hasLastAppBarRect;
    private ABE _edge = ABE.RIGHT;
    private string _monitorDeviceName = string.Empty;

    public bool IsRegistered => _isRegistered;
    public bool IsDockedLeft => _edge == ABE.LEFT;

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

    /// <summary>
    /// Registers the window as an AppBar docked to the configured edge.
    /// </summary>
    public void Register(Window window, int widthPx, bool dockLeft = false) =>
        Register(window, widthPx, widthPx, 1.0, dockLeft);

    public void Register(Window window, int widthPx, double widthWpf, double dpiScale, bool dockLeft = false)
    {
        _edge = dockLeft ? ABE.LEFT : ABE.RIGHT;

        // Prevent duplicate registration (would add duplicate WndProc hooks)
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

    /// <summary>
    /// Clears the last-rect cache so the next SetPosition always reapplies geometry.
    /// </summary>
    public void InvalidatePlacement()
    {
        _hasLastAppBarRect = false;
    }

    /// <summary>
    /// When true, HWND may float outside the reserved AppBar strip (overlay panel).
    /// Disables WM_WINDOWPOSCHANGING clamp for the whole overlay session — not just
    /// the SetWindowPos call — so a later WPF Width layout pass cannot shrink us back.
    /// </summary>
    public void SetOverlayFloating(bool floating) => _clampWindowPos = !floating;

    /// <summary>
    /// Physical AppBar rect for the current monitor/edge (work-area height).
    /// Used to overwrite WM_DPICHANGED's suggested rect so WPF does not center us.
    /// </summary>
    public RECT GetProposedRect(int widthPx) =>
        GetTargetRect(Math.Max(1, widthPx));

    /// <summary>
    /// True when the HWND already matches <paramref name="expected"/> (within tolerance).
    /// </summary>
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
        SetPosition(widthPx, _logicalWidthWpf, MonitorHelper.GetDpiScale(_monitorDeviceName));

    /// <summary>
    /// Sets the AppBar position and reserves screen space.
    /// <paramref name="widthWpf"/> is the logical DIP width (must stay stable across DPI
    /// changes — never derive it from HWND pixels / old DPI).
    /// </summary>
    public void SetPosition(int widthPx, double widthWpf, double dpiScale)
    {
        if (!_isRegistered || _window == null || _isSettingPosition)
            return;

        widthPx = Math.Max(1, widthPx);
        _isSettingPosition = true;
        _currentWidthPx = widthPx;
        _logicalWidthWpf = Math.Max(1, widthWpf);
        _dpiScale = dpiScale > 0 ? dpiScale : 1.0;
        var changed = false;

        try
        {
            var target = GetTargetRect(widthPx);

            var abd = NewAppBarData();
            abd.uEdge = _edge;
            abd.rc = target;

            // Let the shell resolve conflicts with other AppBars (taskbar, etc.)
            SHAppBarMessage(ABM.QUERYPOS, ref abd);

            // QUERYPOS often rewrites onto the primary monitor — re-assert our target.
            abd.rc = target;

            // Skip no-op updates — POSCHANGED / WINDOWPOSCHANGED would otherwise loop forever
            if (_hasLastAppBarRect &&
                _lastAppBarRect.Left == abd.rc.Left &&
                _lastAppBarRect.Top == abd.rc.Top &&
                _lastAppBarRect.Right == abd.rc.Right &&
                _lastAppBarRect.Bottom == abd.rc.Bottom)
            {
                ApplyWindowRect(abd.rc);
                return;
            }

            // MSDN order: SETPOS first, then move the HWND to match
            SHAppBarMessage(ABM.SETPOS, ref abd);
            abd.rc = target;
            SHAppBarMessage(ABM.SETPOS, ref abd);
            abd.rc = target;

            // Publish the rect before ApplyWindowRect so WM_WINDOWPOSCHANGING
            // clamps any WPF follow-up resize to this geometry.
            _lastAppBarRect = abd.rc;
            _hasLastAppBarRect = true;

            ApplyWindowRect(abd.rc);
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

    private RECT GetTargetRect(int widthPx)
    {
        var info = MonitorHelper.Resolve(_monitorDeviceName);
        var monitor = info.Bounds;
        var top = info.WorkArea.Top;
        var bottom = info.WorkArea.Bottom;
        if (bottom <= top)
        {
            top = monitor.Top;
            bottom = monitor.Bottom;
        }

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

    /// <summary>
    /// Moves the HWND in physical pixels only. WPF Width/Height are set by the
    /// caller after DPI has settled (see SnapPlacementLikeClick) — writing them
    /// here with a stale scale is what produced tiny/huge bars.
    /// </summary>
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
                    if (!_isSettingPosition)
                        SetPosition(_currentWidthPx, _logicalWidthWpf, MonitorHelper.GetDpiScale(_monitorDeviceName));
                    handled = true;
                    break;

                case ABN.FULLSCREENAPP:
                    if (_window != null)
                    {
                        bool fullScreen = (long)lParam != 0;
                        _window.Topmost = !fullScreen;
                        if (!fullScreen && !_isSettingPosition)
                            SetPosition(_currentWidthPx, _logicalWidthWpf, MonitorHelper.GetDpiScale(_monitorDeviceName));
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
            // Stop WPF (DPI suggested rect, layout) from resizing/moving us off the
            // AppBar strip — except while we apply our own move, or overlay mode which
            // intentionally floats wider than the reserved strip.
            if (_isRegistered && _hasLastAppBarRect && _clampWindowPos &&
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

    public void RefreshPosition()
    {
        SetPosition(_currentWidthPx, _logicalWidthWpf, MonitorHelper.GetDpiScale(_monitorDeviceName));
    }

    public void SetDockLeft(bool dockLeft)
    {
        var edge = dockLeft ? ABE.LEFT : ABE.RIGHT;
        if (_edge == edge)
            return;

        _edge = edge;
        _hasLastAppBarRect = false;
        if (_isRegistered)
            SetPosition(_currentWidthPx, _logicalWidthWpf, MonitorHelper.GetDpiScale(_monitorDeviceName));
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
