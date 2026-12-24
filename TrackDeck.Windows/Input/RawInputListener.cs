using System.Runtime.InteropServices;
using TrackDeck.Windows.Native;
using static TrackDeck.Windows.Native.Win32Native;

namespace TrackDeck.Windows.Input;

/// <summary>
/// Registers for Precision Touchpad Raw Input (0x0D / 0x05) with RIDEV_INPUTSINK | RIDEV_DEVNOTIFY
/// on a dedicated message-only window thread and raises complete assembled frames.
/// </summary>
public sealed class RawInputListener : IDisposable
{
    private readonly string _className = $"TrackDeckRawInput_{Guid.NewGuid():N}";
    private readonly WndProc _wndProc;
    private readonly Dictionary<nint, HidTouchDevice> _devices = [];
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread? _thread;
    private uint _threadId;
    private nint _hwnd;
    private nint _hInstance;
    private Exception? _startupError;
    private nint _rawBuffer = nint.Zero;
    private int _rawBufferSize;
    private bool _disposed;

    public event Action<RawTouchFrame>? FrameReceived;
    public event Action<TouchDeviceInfo>? DeviceAdded;
    public event Action<nint>? DeviceRemoved;
    public event Action<string>? DiagnosticMessage;

    public long TotalRawReportsReceived => Interlocked.Read(ref _totalReports);
    private long _totalReports;

    public RawInputListener()
    {
        _wndProc = WindowProcedure;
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
            Name = "TrackDeck.RawInput",
            IsBackground = true
        };
        _thread.Start();
        _ready.Wait();

        if (_startupError is not null)
            throw new InvalidOperationException("Failed to start RawInputListener.", _startupError);
    }

    public IReadOnlyList<TouchDeviceInfo> GetConnectedDevices()
    {
        lock (_devices)
        {
            return _devices.Values.Select(d => d.Info).ToList();
        }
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
                "TrackDeck Raw Input Sink",
                0,
                0, 0, 0, 0,
                HWND_MESSAGE,
                nint.Zero,
                _hInstance,
                nint.Zero);

            if (_hwnd == nint.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW(HWND_MESSAGE) failed.");

            // Enumerate already-present Precision Touchpads.
            EnumerateExistingDevices();

            var rid = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = HID_USAGE_PAGE_DIGITIZER,
                    usUsage = HID_USAGE_DIGITIZER_TOUCH_PAD,
                    dwFlags = RIDEV_INPUTSINK | RIDEV_DEVNOTIFY,
                    hwndTarget = _hwnd
                }
            };

            if (!RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "RegisterRawInputDevices failed.");

            DiagnosticMessage?.Invoke("Registered Raw Input for UsagePage=0x0D, Usage=0x05 (RIDEV_INPUTSINK | RIDEV_DEVNOTIFY).");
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
            case WM_INPUT:
                HandleRawInput(lParam);
                // Microsoft Learn: must call DefWindowProc for WM_INPUT cleanup.
                return DefWindowProcW(hWnd, msg, wParam, lParam);

            case WM_INPUT_DEVICE_CHANGE:
                HandleDeviceChange(wParam, lParam);
                return nint.Zero;

            default:
                return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private void EnumerateExistingDevices()
    {
        uint deviceCount = 0;
        uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
        if (GetRawInputDeviceList(null, ref deviceCount, structSize) != 0 || deviceCount == 0)
            return;

        var list = new RAWINPUTDEVICELIST[deviceCount];
        uint fetched = GetRawInputDeviceList(list, ref deviceCount, structSize);
        if (fetched == uint.MaxValue)
            return;

        for (int i = 0; i < fetched; i++)
        {
            if (list[i].dwType == RIM_TYPEHID)
                TryRegisterDevice(list[i].hDevice);
        }
    }

    private void HandleDeviceChange(nuint wParam, nint hDevice)
    {
        if (wParam == GIDC_ARRIVAL)
        {
            TryRegisterDevice(hDevice);
        }
        else if (wParam == GIDC_REMOVAL)
        {
            bool removed;
            lock (_devices)
            {
                if (_devices.Remove(hDevice, out var dev))
                {
                    dev.Dispose();
                    removed = true;
                }
                else
                {
                    removed = false;
                }
            }

            if (removed)
            {
                DiagnosticMessage?.Invoke($"Touchpad removed: 0x{hDevice:X}");
                DeviceRemoved?.Invoke(hDevice);
            }
        }
    }

    private void TryRegisterDevice(nint hDevice)
    {
        lock (_devices)
        {
            if (_devices.ContainsKey(hDevice))
                return;
        }

        var dev = HidTouchDevice.TryCreate(hDevice, msg => DiagnosticMessage?.Invoke(msg));
        if (dev is null)
            return;

        lock (_devices)
        {
            _devices[hDevice] = dev;
        }

        DiagnosticMessage?.Invoke(
            $"Touchpad connected: VID=0x{dev.Info.VendorId:X4} PID=0x{dev.Info.ProductId:X4} " +
            $"Size={dev.Info.WidthMm:F1}x{dev.Info.HeightMm:F1}mm Slots={dev.Info.FingerCollectionCount} " +
            $"Units=[{dev.Info.UnitsSummary}]");
        DeviceAdded?.Invoke(dev.Info);
    }

    private void HandleRawInput(nint hRawInput)
    {
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint dataSize = 0;

        if (GetRawInputData(hRawInput, RID_INPUT, nint.Zero, ref dataSize, headerSize) == uint.MaxValue ||
            dataSize < headerSize + Marshal.SizeOf<RAWHID>())
        {
            return;
        }

        EnsureBuffer((int)dataSize);

        uint copied = GetRawInputData(hRawInput, RID_INPUT, _rawBuffer, ref dataSize, headerSize);
        if (copied == uint.MaxValue || copied < headerSize + Marshal.SizeOf<RAWHID>())
            return;

        var header = Marshal.PtrToStructure<RAWINPUTHEADER>(_rawBuffer);
        if (header.dwType != RIM_TYPEHID)
            return;

        HidTouchDevice? dev;
        lock (_devices)
        {
            _devices.TryGetValue(header.hDevice, out dev);
        }

        if (dev is null)
        {
            TryRegisterDevice(header.hDevice);
            lock (_devices)
            {
                _devices.TryGetValue(header.hDevice, out dev);
            }
            if (dev is null)
                return;
        }

        int rawHidOffset = (int)headerSize;
        var rawHid = Marshal.PtrToStructure<RAWHID>(_rawBuffer + rawHidOffset);
        if (rawHid.dwSizeHid == 0 || rawHid.dwCount == 0)
            return;

        int payloadOffset = rawHidOffset + Marshal.SizeOf<RAWHID>();
        long nowMs = Environment.TickCount64;

        for (uint i = 0; i < rawHid.dwCount; i++)
        {
            int reportOffset = payloadOffset + (int)(i * rawHid.dwSizeHid);
            if (reportOffset + rawHid.dwSizeHid > copied)
                break;

            Interlocked.Increment(ref _totalReports);
            var frame = dev.ProcessReport(_rawBuffer + reportOffset, rawHid.dwSizeHid, nowMs);
            if (frame is not null)
            {
                FrameReceived?.Invoke(frame);
            }
        }
    }

    private void EnsureBuffer(int requiredSize)
    {
        if (requiredSize <= _rawBufferSize)
            return;

        if (_rawBuffer != nint.Zero)
            Marshal.FreeHGlobal(_rawBuffer);

        _rawBufferSize = Math.Max(requiredSize, 512);
        _rawBuffer = Marshal.AllocHGlobal(_rawBufferSize);
    }

    private void CleanupOnThread()
    {
        lock (_devices)
        {
            foreach (var dev in _devices.Values)
                dev.Dispose();
            _devices.Clear();
        }

        if (_rawBuffer != nint.Zero)
        {
            Marshal.FreeHGlobal(_rawBuffer);
            _rawBuffer = nint.Zero;
            _rawBufferSize = 0;
        }

        if (_hwnd != nint.Zero)
        {
            var rid = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = HID_USAGE_PAGE_DIGITIZER,
                    usUsage = HID_USAGE_DIGITIZER_TOUCH_PAD,
                    dwFlags = RIDEV_REMOVE,
                    hwndTarget = nint.Zero
                }
            };
            RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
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
}
