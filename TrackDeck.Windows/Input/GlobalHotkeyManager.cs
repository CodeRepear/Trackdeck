using System.Runtime.InteropServices;
using TrackDeck.Windows.Actions;
using TrackDeck.Windows.Native;
using static TrackDeck.Windows.Native.Win32Native;

namespace TrackDeck.Windows.Input;

/// <summary>
/// Manages system-wide hotkeys on a dedicated message-only window thread:
/// - Emergency disable (always registered): Ctrl+Alt+Shift+T
/// - Configurable toggle hotkey (default Ctrl+Alt+T)
/// - Esc hotkey registered ONLY while TrackDeck is in Active mode
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_APP = 0x8000;
    private const uint WM_APP_SET_ESC = WM_APP + 1;
    private const uint WM_APP_SET_TOGGLE = WM_APP + 2;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int HOTKEY_EMERGENCY = 1;
    private const int HOTKEY_TOGGLE = 2;
    private const int HOTKEY_ESC = 3;

    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_T = 0x54;

    private readonly string _className = $"TrackDeckHotkeys_{Guid.NewGuid():N}";
    private readonly WndProc _wndProc;
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread? _thread;
    private uint _threadId;
    private nint _hwnd;
    private nint _hInstance;
    private Exception? _startupError;
    private bool _disposed;

    private string _pendingToggleChord = "Ctrl+Alt+T";
    private bool _escRegistered;
    private bool _toggleRegistered;
    private bool _emergencyRegistered;

    public event Action? EmergencyDisablePressed;
    public event Action? ToggleHotkeyPressed;
    public event Action? EscapePressed;
    public event Action<string>? DiagnosticMessage;

    public GlobalHotkeyManager()
    {
        _wndProc = WindowProcedure;
    }

    public void Start(string toggleChord)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread is not null)
            return;

        _pendingToggleChord = toggleChord;
        _ready.Reset();
        _startupError = null;

        _thread = new Thread(ThreadMain)
        {
            Name = "TrackDeck.Hotkeys",
            IsBackground = true
        };
        _thread.Start();
        _ready.Wait();

        if (_startupError is not null)
            throw new InvalidOperationException("Failed to start GlobalHotkeyManager.", _startupError);
    }

    public void UpdateToggleHotkey(string chord)
    {
        if (_disposed || _hwnd == nint.Zero)
            return;
        Interlocked.Exchange(ref _pendingToggleChord, chord);
        PostMessageW(_hwnd, WM_APP_SET_TOGGLE, 0, 0);
    }

    public void SetEscapeActive(bool active)
    {
        if (_disposed || _hwnd == nint.Zero)
            return;
        PostMessageW(_hwnd, WM_APP_SET_ESC, active ? (nuint)1 : 0, 0);
    }

    private void ThreadMain()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _hInstance = GetModuleHandleW(null);

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = _hInstance,
                lpszClassName = _className
            };

            if (RegisterClassExW(ref wc) == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed.");

            _hwnd = CreateWindowExW(
                0,
                _className,
                "TrackDeck Hotkey Sink",
                0,
                0, 0, 0, 0,
                HWND_MESSAGE,
                nint.Zero,
                _hInstance,
                nint.Zero);

            if (_hwnd == nint.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW failed.");

            // Always register emergency disable: Ctrl+Alt+Shift+T.
            _emergencyRegistered = RegisterHotKey(_hwnd, HOTKEY_EMERGENCY, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_T);
            if (!_emergencyRegistered)
                DiagnosticMessage?.Invoke("Warning: Could not register emergency hotkey Ctrl+Alt+Shift+T (already in use).");

            ApplyToggleHotkeyOnThread(_pendingToggleChord);
            _ready.Set();

            while (GetMessageW(out MSG msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            _startupError = ex;
            _ready.Set();
        }
        finally
        {
            CleanupOnThread();
        }
    }

    private nint WindowProcedure(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_HOTKEY:
                switch ((int)wParam)
                {
                    case HOTKEY_EMERGENCY:
                        EmergencyDisablePressed?.Invoke();
                        break;
                    case HOTKEY_TOGGLE:
                        ToggleHotkeyPressed?.Invoke();
                        break;
                    case HOTKEY_ESC:
                        EscapePressed?.Invoke();
                        break;
                }
                return nint.Zero;

            case WM_APP_SET_ESC:
                ApplyEscapeOnThread(wParam != 0);
                return nint.Zero;

            case WM_APP_SET_TOGGLE:
                ApplyToggleHotkeyOnThread(Volatile.Read(ref _pendingToggleChord));
                return nint.Zero;

            default:
                return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private void ApplyToggleHotkeyOnThread(string chord)
    {
        if (_toggleRegistered)
        {
            UnregisterHotKey(_hwnd, HOTKEY_TOGGLE);
            _toggleRegistered = false;
        }

        if (string.IsNullOrWhiteSpace(chord))
            return;

        if (!TryParseHotkey(chord, out uint mods, out uint vk))
        {
            DiagnosticMessage?.Invoke($"Invalid toggle hotkey '{chord}'.");
            return;
        }

        _toggleRegistered = RegisterHotKey(_hwnd, HOTKEY_TOGGLE, mods | MOD_NOREPEAT, vk);
        if (!_toggleRegistered)
            DiagnosticMessage?.Invoke($"Could not register toggle hotkey '{chord}' (may already be in use).");
    }

    private void ApplyEscapeOnThread(bool active)
    {
        if (active && !_escRegistered)
        {
            _escRegistered = RegisterHotKey(_hwnd, HOTKEY_ESC, MOD_NOREPEAT, VK_ESCAPE);
        }
        else if (!active && _escRegistered)
        {
            UnregisterHotKey(_hwnd, HOTKEY_ESC);
            _escRegistered = false;
        }
    }

    public static bool TryParseHotkey(string chord, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(chord))
            return false;

        var parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL" or "LCTRL" or "RCTRL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT" or "LALT" or "RALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT" or "LSHIFT" or "RSHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                case "WIN" or "LWIN" or "RWIN" or "META" or "SUPER":
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (vk != 0 || !KeysAction.TryParseKeyToken(part, out ushort parsedVk))
                        return false;
                    vk = parsedVk;
                    break;
            }
        }

        return vk != 0;
    }

    private void CleanupOnThread()
    {
        if (_hwnd != nint.Zero)
        {
            if (_escRegistered)
            {
                UnregisterHotKey(_hwnd, HOTKEY_ESC);
                _escRegistered = false;
            }
            if (_toggleRegistered)
            {
                UnregisterHotKey(_hwnd, HOTKEY_TOGGLE);
                _toggleRegistered = false;
            }
            if (_emergencyRegistered)
            {
                UnregisterHotKey(_hwnd, HOTKEY_EMERGENCY);
                _emergencyRegistered = false;
            }
            DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }

        if (_hInstance != nint.Zero)
        {
            UnregisterClassW(_className, _hInstance);
            _hInstance = nint.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_threadId != 0)
            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);

        _thread?.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
