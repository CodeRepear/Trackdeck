using System.Management;
using System.Runtime.InteropServices;

namespace TrackDeck.Windows.Actions;

/// <summary>
/// Adjusts monitor brightness via WMI (internal laptop panels) and falls back to
/// DDC/CI (dxva2.dll) for external monitors. Caches recent read briefly so fast
/// edge slides update responsively while staying in sync with Fn keys.
/// </summary>
public sealed class BrightnessAction(int deltaPercent) : IAction
{
    private static readonly object CacheLock = new();
    private static int? _cachedWmiLevel;
    private static long _cachedWmiTickMs;
    private const long CacheLifetimeMs = 1500;

    public ActionResult Execute()
    {
        if (TryAdjustWmi(deltaPercent, out int wmiLevel))
            return new ActionResult(true, $"Brightness {wmiLevel}%", Kind: "brightness", Percent: wmiLevel);

        if (TryAdjustDdcCi(deltaPercent, out int ddcLevel))
            return new ActionResult(true, $"Brightness {ddcLevel}%", Kind: "brightness", Percent: ddcLevel);

        return new ActionResult(false, "Brightness control not supported on this display", Kind: "error");
    }

    private static bool TryAdjustWmi(int delta, out int newLevel)
    {
        newLevel = 0;
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            int? current = null;
            long now = Environment.TickCount64;

            lock (CacheLock)
            {
                if (_cachedWmiLevel.HasValue && now - _cachedWmiTickMs <= CacheLifetimeMs)
                    current = _cachedWmiLevel.Value;
            }

            if (current is null)
            {
                using var brightnessSearcher = new ManagementObjectSearcher(scope, new SelectQuery("WmiMonitorBrightness"));
                using var brightnessResults = brightnessSearcher.Get();

                foreach (ManagementObject obj in brightnessResults)
                {
                    using (obj)
                    {
                        if (obj["CurrentBrightness"] is not null)
                        {
                            current = Convert.ToByte(obj["CurrentBrightness"]);
                            break;
                        }
                    }
                }
            }

            if (current is null)
                return false;

            int target = Math.Clamp(current.Value + delta, 0, 100);
            bool applied = false;

            using var methodSearcher = new ManagementObjectSearcher(scope, new SelectQuery("WmiMonitorBrightnessMethods"));
            using var methodResults = methodSearcher.Get();
            foreach (ManagementObject obj in methodResults)
            {
                using (obj)
                {
                    obj.InvokeMethod("WmiSetBrightness", [1u, (byte)target]);
                    applied = true;
                    break;
                }
            }

            if (applied)
            {
                lock (CacheLock)
                {
                    _cachedWmiLevel = target;
                    _cachedWmiTickMs = Environment.TickCount64;
                }
                newLevel = target;
                return true;
            }
        }
        catch
        {
            lock (CacheLock)
            {
                _cachedWmiLevel = null;
            }
        }

        return false;
    }

    private static bool TryAdjustDdcCi(int delta, out int newPercent)
    {
        newPercent = 0;
        try
        {
            GetCursorPos(out var pt);
            nint hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTOPRIMARY);
            if (hMonitor == nint.Zero)
                return false;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return false;

            var monitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return false;

            try
            {
                foreach (var pm in monitors)
                {
                    if (!GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out uint cur, out uint max))
                        continue;
                    if (max <= min)
                        continue;

                    double span = max - min;
                    double curPct = (cur - min) / span * 100.0;
                    double nextPct = Math.Clamp(curPct + delta, 0.0, 100.0);
                    uint nextVal = (uint)Math.Clamp(Math.Round(min + span * nextPct / 100.0), min, max);

                    if (SetMonitorBrightness(pm.hPhysicalMonitor, nextVal))
                    {
                        newPercent = (int)Math.Round(nextPct);
                        return true;
                    }
                }
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
            // DDC/CI unavailable.
        }

        return false;
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        nint hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(
        uint dwPhysicalMonitorArraySize,
        [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(
        nint hMonitor,
        out uint pdwMinimumBrightness,
        out uint pdwCurrentBrightness,
        out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);
}
