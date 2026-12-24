using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TrackDeck.Windows.Actions;

public sealed class LaunchAction(
    string target,
    string? arguments = null,
    bool maximizeIfRunning = false) : IAction
{
    public ActionResult Execute()
    {
        if (string.IsNullOrWhiteSpace(target))
            return new ActionResult(false, "Launch target is empty", Kind: "error");

        try
        {
            string displayName = Path.GetFileNameWithoutExtension(target);

            if (maximizeIfRunning && TryFocusAndMaximizeExisting(target, out string? focusedName))
                return new ActionResult(true, $"Maximized {focusedName ?? displayName}", Kind: "launch");

            var psi = new ProcessStartInfo
            {
                FileName = target,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };
            Process.Start(psi);
            return new ActionResult(true, $"Launched {displayName}", Kind: "launch");
        }
        catch (Exception ex)
        {
            return new ActionResult(false, $"Launch failed ({target}): {ex.Message}", Kind: "error");
        }
    }

    private static bool TryFocusAndMaximizeExisting(string target, out string? matchedName)
    {
        matchedName = null;
        string? exePath = ResolveExecutablePath(target);
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        string procName = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(procName))
            return false;

        var matchingPids = new HashSet<uint>();
        Process[] procs;
        try
        {
            procs = Process.GetProcessesByName(procName);
        }
        catch
        {
            return false;
        }

        try
        {
            foreach (var p in procs)
            {
                matchingPids.Add((uint)p.Id);
            }

            if (matchingPids.Count == 0)
                return false;

            nint foundHwnd = nint.Zero;

            // Prefer MainWindowHandle when non-zero.
            foreach (var p in procs)
            {
                if (p.MainWindowHandle != nint.Zero && IsWindowVisible(p.MainWindowHandle))
                {
                    foundHwnd = p.MainWindowHandle;
                    break;
                }
            }

            // Fallback: enumerate visible top-level windows belonging to any matching PID
            // (handles multi-process Electron/Chromium apps like Chrome, Brave, VS Code, Antigravity).
            if (foundHwnd == nint.Zero)
            {
                EnumWindows((hWnd, _) =>
                {
                    if (!IsWindowVisible(hWnd) || GetWindow(hWnd, GW_OWNER) != nint.Zero)
                        return true;

                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (matchingPids.Contains(pid) && GetWindowTextLengthW(hWnd) > 0)
                    {
                        foundHwnd = hWnd;
                        return false;
                    }
                    return true;
                }, nint.Zero);
            }

            if (foundHwnd == nint.Zero)
                return false;

            if (IsIconic(foundHwnd))
                ShowWindowAsync(foundHwnd, SW_RESTORE);

            ShowWindowAsync(foundHwnd, SW_MAXIMIZE);
            SetForegroundWindow(foundHwnd);
            matchedName = procName;
            return true;
        }
        finally
        {
            foreach (var p in procs)
                p.Dispose();
        }
    }

    /// <summary>
    /// Resolves Windows .lnk shortcuts (e.g. Start Menu links) to their underlying target executable
    /// so process lookup matches running instances accurately.
    /// </summary>
    internal static string? ResolveExecutablePath(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        string trimmed = target.Trim().Trim('"');
        if (trimmed.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is not null)
                {
                    dynamic? shell = Activator.CreateInstance(shellType);
                    if (shell is not null)
                    {
                        dynamic shortcut = shell.CreateShortcut(trimmed);
                        string? resolved = shortcut?.TargetPath as string;
                        if (!string.IsNullOrWhiteSpace(resolved))
                            return resolved;
                    }
                }
            }
            catch
            {
                // Fall back to filename if COM resolution is unavailable.
            }
        }

        return trimmed;
    }

    private const int SW_MAXIMIZE = 3;
    private const int SW_RESTORE = 9;
    private const uint GW_OWNER = 4;

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
