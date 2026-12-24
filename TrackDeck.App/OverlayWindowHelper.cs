using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TrackDeck.App;

internal readonly record struct MonitorBounds(
    int WorkLeftPx,
    int WorkTopPx,
    int WorkWidthPx,
    int WorkHeightPx,
    double DpiScaleX,
    double DpiScaleY);

internal static class OverlayWindowHelper
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const int WM_NCHITTEST = 0x0084;
    private static readonly nint HTTRANSPARENT = new(-1);

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const int MDT_EFFECTIVE_DPI = 0;

    private static readonly nint HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;

    // Neutral dark smoky tint base (0xAABBGGRR): adapts cleanly to ANY app/wallpaper behind it.
    private const uint NeutralAcrylicRgb = 0x001A1614; // R=0x14, G=0x16, B=0x1A

    public static void MakeClickThroughNoActivate(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        // Avoid WS_EX_LAYERED so DWM Acrylic blur stays active on Windows 11 even when inactive.
        long exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new nint(exStyle));

        // Guarantee click-through on all hit tests even without WS_EX_LAYERED.
        HwndSource.FromHwnd(hwnd)?.AddHook(ClickThroughWndProc);
    }

    private static nint ClickThroughWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST)
        {
            handled = true;
            return HTTRANSPARENT;
        }
        return nint.Zero;
    }

    public static bool TryExcludeFromCapture(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return false;

        try
        {
            return SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Applies live Windows 11 Acrylic blur to always-inactive overlay windows using
    /// SetWindowCompositionAttribute (ACCENT_ENABLE_ACRYLICBLURBEHIND), which continues
    /// to blur and adapt to underlying app colors even when the window does not have focus.
    /// </summary>
    public static void ApplyOverlayAcrylic(Window window, bool enableAcrylic, double tintAlpha = 0.28)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        try
        {
            int useDark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

            int cornerPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int borderColor = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is not null)
            {
                source.CompositionTarget.BackgroundColor = enableAcrylic
                    ? Colors.Transparent
                    : System.Windows.Media.Color.FromRgb(22, 24, 30);
            }

            MARGINS margins = enableAcrylic
                ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 }
                : new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            uint alphaByte = (uint)Math.Clamp(Math.Round(tintAlpha * 255.0), 0, 255);
            var accent = new ACCENT_POLICY
            {
                AccentState = enableAcrylic
                    ? ACCENT_STATE.ACCENT_ENABLE_ACRYLICBLURBEHIND
                    : ACCENT_STATE.ACCENT_DISABLED,
                AccentFlags = enableAcrylic ? 2 : 0,
                GradientColor = enableAcrylic ? (alphaByte << 24) | NeutralAcrylicRgb : 0u,
                AnimationId = 0
            };

            SetAccentPolicy(hwnd, ref accent);
            SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER);
        }
        catch
        {
            // Fallback cleanly on unsupported builds.
        }
    }

    public static void UpdateOverlayAcrylicAlpha(Window window, double tintAlpha)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        try
        {
            uint alphaByte = (uint)Math.Clamp(Math.Round(tintAlpha * 255.0), 0, 255);
            var accent = new ACCENT_POLICY
            {
                AccentState = ACCENT_STATE.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = (alphaByte << 24) | NeutralAcrylicRgb,
                AnimationId = 0
            };
            SetAccentPolicy(hwnd, ref accent);
        }
        catch
        {
            // Ignore on unsupported builds.
        }
    }

    /// <summary>
    /// Applies official Windows 11 DWM Acrylic backdrop to interactive windows (Settings).
    /// </summary>
    public static void ApplyWindowChromeGlass(Window window, bool enableAcrylic)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        try
        {
            int useDark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

            int cornerPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int backdrop = enableAcrylic ? DWMSBT_TRANSIENTWINDOW : DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is not null)
            {
                source.CompositionTarget.BackgroundColor = enableAcrylic
                    ? Colors.Transparent
                    : System.Windows.Media.Color.FromRgb(18, 22, 30);
            }

            MARGINS margins = enableAcrylic
                ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 }
                : new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            if (enableAcrylic)
                SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER);
        }
        catch
        {
            // Older Windows 10 builds skip DWMWA_SYSTEMBACKDROP_TYPE.
        }
    }

    private static void SetAccentPolicy(nint hwnd, ref ACCENT_POLICY accent)
    {
        int size = Marshal.SizeOf<ACCENT_POLICY>();
        nint ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, fDeleteOld: false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WINDOWCOMPOSITIONATTRIB.WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static MonitorBounds GetCursorMonitorWorkArea()
    {
        GetCursorPos(out var pt);
        nint hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTOPRIMARY);

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMonitor != nint.Zero && GetMonitorInfoW(hMonitor, ref mi))
        {
            double scaleX = 1.0;
            double scaleY = 1.0;
            try
            {
                if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
                {
                    scaleX = dpiX / 96.0;
                    scaleY = dpiY / 96.0;
                }
            }
            catch
            {
                // Fallback to 96 DPI scale.
            }

            return new MonitorBounds(
                mi.rcWork.Left,
                mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left,
                mi.rcWork.Bottom - mi.rcWork.Top,
                scaleX,
                scaleY);
        }

        return new MonitorBounds(
            0, 0,
            (int)SystemParameters.WorkArea.Width,
            (int)SystemParameters.WorkArea.Height,
            1.0, 1.0);
    }

    public static void MoveTopMostNoActivatePx(Window window, int xPx, int yPx, int widthPx, int heightPx)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        SetWindowPos(hwnd, HWND_TOPMOST, xPx, yPx, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private enum ACCENT_STATE
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_GRADIENT = 1,
        ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
        ACCENT_INVALID_STATE = 5
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public ACCENT_STATE AccentState;
        public int AccentFlags;
        public uint GradientColor; // 0xAABBGGRR
        public int AnimationId;
    }

    private enum WINDOWCOMPOSITIONATTRIB
    {
        WCA_ACCENT_POLICY = 19
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public WINDOWCOMPOSITIONATTRIB Attribute;
        public nint Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(nint hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hWnd, ref MARGINS pMarInset);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
