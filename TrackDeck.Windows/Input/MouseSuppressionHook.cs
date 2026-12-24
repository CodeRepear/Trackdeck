using System.Runtime.InteropServices;
using static TrackDeck.Windows.Native.Win32Native;

namespace TrackDeck.Windows.Input;

/// <summary>
/// Dedicated-thread WH_MOUSE_LL hook that blocks pointer move, button, and wheel events
/// based purely on volatile flags and TickCount64 so the callback never blocks.
/// </summary>
public sealed class MouseSuppressionHook : IDisposable
{
    public const int DefaultTailMs = 100;

    private readonly LowLevelMouseProc _proc;
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread? _thread;
    private uint _threadId;
    private nint _hookHandle;
    private Exception? _startupError;
    private bool _disposed;

    // Volatile state read inside the hook callback (zero locks, zero allocations).
    private volatile bool _suppressionArmed;
    private volatile bool _forceSuppressAll;
    private volatile bool _contactDown;
    private long _suppressUntilTickMs; // Accessed via Volatile.Read/Write.

    // Lock-free counters for measuring leakage / diagnostics.
    private long _suppressedEvents;
    private long _passedEvents;
    private long _passedWhileArmedEvents;
    private int _observedFlagsMask;

    public long SuppressedEvents => Interlocked.Read(ref _suppressedEvents);
    public long PassedEvents => Interlocked.Read(ref _passedEvents);
    public long PassedWhileArmedEvents => Interlocked.Read(ref _passedWhileArmedEvents);
    public uint ObservedFlagsMask => unchecked((uint)Volatile.Read(ref _observedFlagsMask));

    public bool IsArmed
    {
        get => _suppressionArmed;
        set => _suppressionArmed = value;
    }

    public bool ForceSuppressAll
    {
        get => _forceSuppressAll;
        set => _forceSuppressAll = value;
    }

    public bool IsCurrentlySuppressing
    {
        get
        {
            if (_forceSuppressAll)
                return true;
            if (!_suppressionArmed)
                return false;
            return _contactDown || Environment.TickCount64 <= Volatile.Read(ref _suppressUntilTickMs);
        }
    }

    public MouseSuppressionHook()
    {
        _proc = HookCallback;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread is not null)
            return;

        _ready.Reset();
        _startupError = null;
        _thread = new Thread(ThreadMain)
        {
            Name = "TrackDeck.MouseHook",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
        _ready.Wait();

        if (_startupError is not null)
            throw new InvalidOperationException("Failed to install WH_MOUSE_LL hook.", _startupError);
    }

    public void NotifyContactState(bool anyContactDown, int tailMs = DefaultTailMs)
    {
        if (anyContactDown)
        {
            _contactDown = true;
            Volatile.Write(ref _suppressUntilTickMs, Environment.TickCount64 + tailMs);
        }
        else if (_contactDown)
        {
            _contactDown = false;
            Volatile.Write(ref _suppressUntilTickMs, Environment.TickCount64 + tailMs);
        }
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref _suppressedEvents, 0);
        Interlocked.Exchange(ref _passedEvents, 0);
        Interlocked.Exchange(ref _passedWhileArmedEvents, 0);
        Volatile.Write(ref _observedFlagsMask, 0);
    }

    private void ThreadMain()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            // Force message queue creation before signaling ready so PostThreadMessageW won't race.
            PeekMessageW(out _, nint.Zero, 0, 0, PM_NOREMOVE);

            nint hMod = GetModuleHandleW(null);
            _hookHandle = SetWindowsHookExW(WH_MOUSE_LL, _proc, hMod, 0);
            if (_hookHandle == nint.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetWindowsHookExW(WH_MOUSE_LL) failed.");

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
            UnhookIfActive();
        }
    }

    private nint HookCallback(int nCode, nuint wParam, nint lParam)
    {
        if (nCode >= 0 && IsSuppressedMessage((uint)wParam))
        {
            if (lParam != nint.Zero)
            {
                // Read flags directly at offset 12 (MSLLHOOKSTRUCT: pt(8), mouseData(4), flags(4)).
                int flags = Marshal.ReadInt32(lParam, 12);
                Interlocked.Or(ref _observedFlagsMask, flags);
            }

            bool suppress = _forceSuppressAll ||
                (_suppressionArmed && (_contactDown || Environment.TickCount64 <= Volatile.Read(ref _suppressUntilTickMs)));

            if (suppress)
            {
                Interlocked.Increment(ref _suppressedEvents);
                return new nint(1);
            }

            Interlocked.Increment(ref _passedEvents);
            if (_suppressionArmed)
                Interlocked.Increment(ref _passedWhileArmedEvents);
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static bool IsSuppressedMessage(uint msg) => msg is
        WM_MOUSEMOVE or
        WM_LBUTTONDOWN or WM_LBUTTONUP or WM_LBUTTONDBLCLK or
        WM_RBUTTONDOWN or WM_RBUTTONUP or WM_RBUTTONDBLCLK or
        WM_MBUTTONDOWN or WM_MBUTTONUP or WM_MBUTTONDBLCLK or
        WM_XBUTTONDOWN or WM_XBUTTONUP or WM_XBUTTONDBLCLK or
        WM_MOUSEWHEEL or WM_MOUSEHWHEEL;

    private void UnhookIfActive()
    {
        nint handle = Interlocked.Exchange(ref _hookHandle, nint.Zero);
        if (handle != nint.Zero)
            UnhookWindowsHookEx(handle);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _suppressionArmed = false;
        _forceSuppressAll = false;
        _contactDown = false;

        if (_threadId != 0)
            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);

        if (_thread is not null && !_thread.Join(TimeSpan.FromSeconds(2)))
            UnhookIfActive();

        _ready.Dispose();
    }
}
