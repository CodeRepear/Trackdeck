using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using TrackDeck.Core;
using TrackDeck.Core.Shapes;
using TrackDeck.Windows;
using TrackDeck.Windows.Actions;
using TrackDeck.Windows.Input;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace TrackDeck.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private TrackDeckConfig _config = TrackDeckConfig.CreateDefault();
    private string _configPath = ConfigStore.DefaultConfigPath;

    private readonly object _engineLock = new();
    private GestureEngine? _engine;
    private DollarOneRecognizer? _recognizer;
    private RawInputListener? _rawInput;
    private MouseSuppressionHook? _mouseHook;
    private ActionDispatcher? _dispatcher;
    private GlobalHotkeyManager? _hotkeys;
    private DispatcherTimer? _idleTimer;

    private NotifyIcon? _notifyIcon;
    private Icon? _iconNormal;
    private Icon? _iconActive;
    private Icon? _iconDisabled;
    private ToolStripMenuItem? _toggleActiveItem;
    private ToolStripMenuItem? _emergencyItem;
    private ToolStripMenuItem? _edgesAlwaysOnItem;
    private ToolStripMenuItem? _showOverlayItem;
    private ToolStripMenuItem? _liquidGlassItem;
    private ToolStripMenuItem? _startupItem;

    private OverlayWindow? _overlayWindow;
    private ActionHudWindow? _hudWindow;
    private SettingsWindow? _settingsWindow;
    private OverlaySnapshot? _pendingSnapshot;
    private int _overlayRenderPending;
    private double _padWidthMm = 122.0;
    private double _padHeightMm = 77.0;

    // Optional hook used by SettingsWindow when recording custom shape samples.
    private Action<StrokeCompletedEvent>? _strokeRecorder;

    private volatile bool _emergencyDisabled;
    private bool _shuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\TrackDeck.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("TrackDeck is already running in the system tray.", "TrackDeck", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            SafeCleanup();
            if (args.ExceptionObject is Exception ex)
                Debug.WriteLine($"Unhandled exception: {ex}");
        };
        DispatcherUnhandledException += (_, args) =>
        {
            SafeCleanup();
            MessageBox.Show($"TrackDeck encountered an unexpected error and unhooked safely:\n{args.Exception.Message}", "TrackDeck", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown();
        };

        var (loaded, warning) = ConfigStore.Load(_configPath);
        _config = loaded;

        _engine = new GestureEngine(_config);
        _recognizer = new DollarOneRecognizer(_config.Shapes);
        _dispatcher = new ActionDispatcher();
        _dispatcher.ActionExecuted += OnActionExecuted;

        _mouseHook = new MouseSuppressionHook();
        _rawInput = new RawInputListener();
        _rawInput.FrameReceived += OnRawFrameReceived;
        _rawInput.DeviceAdded += info =>
        {
            _padWidthMm = info.WidthMm;
            _padHeightMm = info.HeightMm;
            Dispatcher.BeginInvoke(() => _overlayWindow?.Configure(_config.Overlay, info.WidthMm, info.HeightMm));
        };
        _rawInput.DiagnosticMessage += msg => Debug.WriteLine($"[RawInput] {msg}");

        _hotkeys = new GlobalHotkeyManager();
        _hotkeys.EmergencyDisablePressed += OnEmergencyDisablePressed;
        _hotkeys.ToggleHotkeyPressed += OnToggleHotkeyPressed;
        _hotkeys.EscapePressed += OnEscapePressed;
        _hotkeys.DiagnosticMessage += msg => ShowBalloon("TrackDeck", msg, ToolTipIcon.Warning);

        _overlayWindow = new OverlayWindow();
        _overlayWindow.Configure(_config.Overlay, _padWidthMm, _padHeightMm);
        _hudWindow = new ActionHudWindow();
        _hudWindow.SetLiquidGlassMode(_config.Overlay.LiquidGlassUi);

        InitializeTray();

        try
        {
            _mouseHook.Start();
            _rawInput.Start();
            _hotkeys.Start(_config.Activation.ToggleHotkey);
        }
        catch (Exception ex)
        {
            SafeCleanup();
            MessageBox.Show($"TrackDeck failed to initialize input hooks:\n{ex.Message}", "TrackDeck", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _idleTimer.Tick += (_, _) =>
        {
            if (_emergencyDisabled || _engine is null || _strokeRecorder is not null)
                return;

            EngineOutput output;
            lock (_engineLock)
            {
                output = _engine.Tick(Environment.TickCount64);
            }
            ApplyEngineOutput(output);
        };
        _idleTimer.Start();

        UpdateTrayState(OperatingMode.Normal);

        if (warning is not null)
            ShowBalloon("TrackDeck Config Restored", warning, ToolTipIcon.Warning);

        if (!_config.FirstRunCompleted)
        {
            _config.FirstRunCompleted = true;
            ConfigStore.SaveAtomic(_configPath, _config);

            MessageBox.Show(
                "Welcome to TrackDeck!\n\n" +
                "1. Windows does not let apps block built-in multi-finger gestures. " +
                "Open Windows Settings → Bluetooth & devices → Touchpad → Four-finger gestures " +
                "and set them to \"Nothing\" so four-finger tap toggles TrackDeck cleanly.\n\n" +
                "2. Controls:\n" +
                "   • Enter/Exit Active mode: Four-finger tap or " + _config.Activation.ToggleHotkey + "\n" +
                "   • Exit Active mode: Single tap in center, Esc, or idle timeout\n" +
                "   • Emergency disable (always on): Ctrl+Alt+Shift+T\n\n" +
                "Note: TrackDeck runs without elevation, so key chords cannot be sent to elevated (admin) windows.",
                "TrackDeck Setup",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else
        {
            ShowBalloon("TrackDeck", $"Running. Four-finger tap or {_config.Activation.ToggleHotkey} to activate.", ToolTipIcon.Info);
        }
    }

    internal TrackDeckConfig CurrentConfig => _config;
    internal string ConfigPath => _configPath;
    internal double PadWidthMm => _padWidthMm;
    internal double PadHeightMm => _padHeightMm;

    internal void ApplyUpdatedConfig(TrackDeckConfig newConfig)
    {
        _config = newConfig;
        ConfigStore.SaveAtomic(_configPath, _config);

        lock (_engineLock)
        {
            _engine?.UpdateConfig(_config);
            _recognizer?.ReloadCustomTemplates(_config.Shapes);
        }

        _hotkeys?.UpdateToggleHotkey(_config.Activation.ToggleHotkey);
        _overlayWindow?.Configure(_config.Overlay, _padWidthMm, _padHeightMm);
        _hudWindow?.SetLiquidGlassMode(_config.Overlay.LiquidGlassUi);
        if (_edgesAlwaysOnItem is not null)
            _edgesAlwaysOnItem.Checked = _config.Activation.EdgesAlwaysOn;
        if (_showOverlayItem is not null)
            _showOverlayItem.Checked = _config.Overlay.ShowOnFourFingerTap;
        if (_liquidGlassItem is not null)
            _liquidGlassItem.Checked = _config.Overlay.LiquidGlassUi;
        if (_startupItem is not null)
        {
            bool enabled = StartupManager.IsEnabled();
            if (_startupItem.Checked != enabled)
                _startupItem.Checked = enabled;
        }

        if (!_config.Overlay.ShowOnFourFingerTap)
            _overlayWindow?.HideImmediately();
    }

    internal void SetStrokeRecorder(Action<StrokeCompletedEvent>? recorder)
    {
        _strokeRecorder = recorder;
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this, _config);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void InitializeTray()
    {
        _iconNormal = TrayIconFactory.CreatePadIcon(Color.FromArgb(148, 163, 184), Color.FromArgb(30, 41, 59), Color.FromArgb(203, 213, 225));
        _iconActive = TrayIconFactory.CreatePadIcon(Color.FromArgb(56, 189, 248), Color.FromArgb(12, 74, 110), Color.FromArgb(125, 211, 252));
        _iconDisabled = TrayIconFactory.CreatePadIcon(Color.FromArgb(248, 113, 113), Color.FromArgb(69, 10, 10), Color.FromArgb(252, 165, 165));

        var menu = new ContextMenuStrip();

        _toggleActiveItem = new ToolStripMenuItem("Activate TrackDeck", null, (_, _) => ToggleActiveMode(ModeChangeReason.Manual));
        menu.Items.Add(_toggleActiveItem);

        var settingsItem = new ToolStripMenuItem("Settings...", null, (_, _) => OpenSettings());
        settingsItem.Font = new Font(settingsItem.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(settingsItem);

        _edgesAlwaysOnItem = new ToolStripMenuItem("Edges Always On")
        {
            CheckOnClick = true,
            Checked = _config.Activation.EdgesAlwaysOn
        };
        _edgesAlwaysOnItem.CheckedChanged += (_, _) =>
        {
            _config.Activation.EdgesAlwaysOn = _edgesAlwaysOnItem.Checked;
            ConfigStore.SaveAtomic(_configPath, _config);
            lock (_engineLock)
            {
                _engine?.UpdateConfig(_config);
            }
        };
        menu.Items.Add(_edgesAlwaysOnItem);

        _showOverlayItem = new ToolStripMenuItem("Show Overlay on Activate")
        {
            CheckOnClick = true,
            Checked = _config.Overlay.ShowOnFourFingerTap
        };
        _showOverlayItem.CheckedChanged += (_, _) =>
        {
            _config.Overlay.ShowOnFourFingerTap = _showOverlayItem.Checked;
            ConfigStore.SaveAtomic(_configPath, _config);
            if (!_showOverlayItem.Checked)
                _overlayWindow?.HideImmediately();
        };
        menu.Items.Add(_showOverlayItem);

        _liquidGlassItem = new ToolStripMenuItem("Acrylic Glass UI")
        {
            CheckOnClick = true,
            Checked = _config.Overlay.LiquidGlassUi
        };
        _liquidGlassItem.CheckedChanged += (_, _) =>
        {
            _config.Overlay.LiquidGlassUi = _liquidGlassItem.Checked;
            ConfigStore.SaveAtomic(_configPath, _config);
            _overlayWindow?.Configure(_config.Overlay, _padWidthMm, _padHeightMm);
            _hudWindow?.SetLiquidGlassMode(_config.Overlay.LiquidGlassUi);
        };
        menu.Items.Add(_liquidGlassItem);

        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = StartupManager.IsEnabled()
        };
        _startupItem.CheckedChanged += (_, _) =>
        {
            var (ok, err) = StartupManager.SetEnabled(_startupItem.Checked);
            if (!ok)
            {
                _startupItem.Checked = StartupManager.IsEnabled();
                ShowBalloon("TrackDeck", $"Could not update startup setting: {err}", ToolTipIcon.Warning);
            }
        };
        menu.Items.Add(_startupItem);

        _emergencyItem = new ToolStripMenuItem("Emergency Disable (Ctrl+Alt+Shift+T)", null, (_, _) => SetEmergencyDisabled(!_emergencyDisabled));
        menu.Items.Add(_emergencyItem);

        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Open Config Folder", null, (_, _) =>
        {
            string? dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
        });

        menu.Items.Add("Reload Config", null, (_, _) => ReloadConfig());

        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Exit", null, (_, _) => Shutdown());

        _notifyIcon = new NotifyIcon
        {
            Icon = _iconNormal,
            Text = "TrackDeck — Normal",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ToggleActiveMode(ModeChangeReason.Manual);
    }

    private void OnRawFrameReceived(RawTouchFrame raw)
    {
        if (_emergencyDisabled || _engine is null)
            return;

        var contacts = new TouchContact[raw.Contacts.Count];
        for (int i = 0; i < raw.Contacts.Count; i++)
        {
            var c = raw.Contacts[i];
            contacts[i] = new TouchContact(c.ContactId, c.TipSwitch, c.Confidence, c.X, c.Y, c.XMm, c.YMm);
        }

        var frame = new TouchFrame(raw.TimestampMs, raw.PadWidthMm, raw.PadHeightMm, contacts);

        EngineOutput output;
        lock (_engineLock)
        {
            output = _engine.ProcessFrame(frame);
        }

        bool armHook = !_emergencyDisabled && (output.Mode == OperatingMode.Active || output.ShouldSuppressPointer);
        if (_mouseHook is not null)
        {
            _mouseHook.IsArmed = armHook;
            _mouseHook.NotifyContactState(output.ShouldSuppressPointer);
        }

        if (output.Events.Count > 0)
            ApplyEngineOutput(output);

        if (output.Mode == OperatingMode.Active && _config.Overlay.ShowOnFourFingerTap)
            ScheduleOverlayRender(output);
    }

    private void ScheduleOverlayRender(EngineOutput output)
    {
        var snapshot = new OverlaySnapshot(
            _config.Zones,
            output.ConfidentContacts,
            output.LiveStroke,
            output.ActiveZoneId);

        Interlocked.Exchange(ref _pendingSnapshot, snapshot);
        if (Interlocked.CompareExchange(ref _overlayRenderPending, 1, 0) == 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Interlocked.Exchange(ref _overlayRenderPending, 0);
                var latest = Interlocked.Exchange(ref _pendingSnapshot, null);
                if (latest is not null)
                    _overlayWindow?.UpdateSnapshot(latest);
            });
        }
    }

    private void ApplyEngineOutput(EngineOutput output)
    {
        if (_mouseHook is not null)
        {
            bool armHook = !_emergencyDisabled && (output.Mode == OperatingMode.Active || output.ShouldSuppressPointer);
            _mouseHook.IsArmed = armHook;
            _mouseHook.NotifyContactState(output.ShouldSuppressPointer);
        }

        foreach (var evt in output.Events)
        {
            switch (evt)
            {
                case ModeChangedEvent modeEvt:
                    bool isActive = modeEvt.NewMode == OperatingMode.Active;
                    _hotkeys?.SetEscapeActive(isActive);
                    Dispatcher.BeginInvoke(() =>
                    {
                        UpdateTrayState(modeEvt.NewMode);
                        if (isActive && _config.Overlay.ShowOnFourFingerTap)
                        {
                            _overlayWindow?.Configure(_config.Overlay, _padWidthMm, _padHeightMm);
                            _overlayWindow?.ShowOverlay(new OverlaySnapshot(_config.Zones, [], [], null));
                        }
                        else if (isActive)
                        {
                            // Overlay disabled: briefly show "Active" HUD so user knows gestures are live.
                            _hudWindow?.ShowResult(new ActionResult(true, "Active", Kind: "active"));
                        }
                        else
                        {
                            _overlayWindow?.FadeOutAndHide();
                        }
                    });
                    break;

                case ZoneSlideStepEvent slideEvt:
                    ExecuteConfiguredAction(slideEvt.Action);
                    break;

                case ZoneTappedEvent tapEvt:
                    ExecuteConfiguredAction(tapEvt.Action);
                    break;

                case StrokeCompletedEvent strokeEvt:
                    HandleStrokeCompleted(strokeEvt);
                    break;
            }
        }
    }

    private void HandleStrokeCompleted(StrokeCompletedEvent strokeEvt)
    {
        var recorder = _strokeRecorder;
        if (recorder is not null)
        {
            Dispatcher.BeginInvoke(() => recorder(strokeEvt));
            return;
        }

        if (_recognizer is null)
            return;

        ShapeMatchResult match;
        ShapeConfig? binding;
        lock (_engineLock)
        {
            match = _recognizer.Recognize(
                strokeEvt.Points,
                strokeEvt.PathLengthMm,
                _config.ShapeRecognition.ScoreThreshold,
                _config.ShapeRecognition.MinStrokeLengthMm);

            binding = match.Matched && match.Name is not null
                ? _config.Shapes.FirstOrDefault(s => string.Equals(s.Name, match.Name, StringComparison.OrdinalIgnoreCase))
                : null;
        }

        if (!match.Matched || match.Name is null)
        {
            ShowFeedback(new ActionResult(false, "No match", Kind: "shape"));
            return;
        }

        if (binding is null || string.Equals(binding.Action.Type, "none", StringComparison.OrdinalIgnoreCase))
        {
            ShowFeedback(new ActionResult(true, $"{Capitalize(match.Name)} (unassigned)", Kind: "shape"));
            return;
        }

        ShowFeedback(new ActionResult(true, $"{Capitalize(match.Name)}: {binding.Action.Describe()}", Kind: "shape"));
        ExecuteConfiguredAction(binding.Action);
    }

    private void ExecuteConfiguredAction(ActionConfig config)
    {
        IAction? action = ActionFactory.Create(config);
        if (action is null)
            return;

        if (config.ShouldExitAndHideBeforeExecute())
        {
            // Exit Active mode, disarm pointer hook, and hide overlay immediately before
            // triggering screenshot shortcuts so the overlay never appears in the capture
            // and the user can immediately drag the snip box without cancelling it.
            if (_engine is not null)
            {
                lock (_engineLock)
                {
                    _engine.SetMode(OperatingMode.Normal, Environment.TickCount64, ModeChangeReason.Manual);
                }
            }

            if (_mouseHook is not null)
            {
                _mouseHook.IsArmed = false;
                _mouseHook.NotifyContactState(false, 0);
            }

            _hotkeys?.SetEscapeActive(false);

            Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
            {
                _overlayWindow?.HideImmediately();
                _hudWindow?.HideImmediately();
                UpdateTrayState(OperatingMode.Normal);
            });

            var silentAction = new SilentAction(action);
            _ = Task.Run(async () =>
            {
                await Task.Delay(140);
                _dispatcher?.Enqueue(silentAction);
            });
            return;
        }

        _dispatcher?.Enqueue(action);
    }

    private void OnActionExecuted(ActionResult result)
    {
        if (result.SuppressHud)
            return;

        ShowFeedback(result);

        if (!result.Success)
            Debug.WriteLine($"[Action Error] {result.Message}");
        else
            Debug.WriteLine($"[Action] {result.Message}");
    }

    private void ShowFeedback(ActionResult result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // While Active overlay is visible, display meter/feedback right in its center.
            // Otherwise (e.g. Normal mode with EdgesAlwaysOn), use the Windows 11-style HUD pill.
            if (_overlayWindow is not null && _overlayWindow.IsOverlayShowing)
                _overlayWindow.ShowCenterFeedback(result);
            else
                _hudWindow?.ShowResult(result);
        });
    }

    private void OnToggleHotkeyPressed()
    {
        if (_emergencyDisabled)
            return;
        ToggleActiveMode(ModeChangeReason.Hotkey);
    }

    private void OnEscapePressed()
    {
        if (_emergencyDisabled || _engine is null)
            return;

        EngineOutput output;
        lock (_engineLock)
        {
            if (_engine.Mode != OperatingMode.Active)
                return;
            output = _engine.SetMode(OperatingMode.Normal, Environment.TickCount64, ModeChangeReason.Escape);
        }
        ApplyEngineOutput(output);
    }

    private void OnEmergencyDisablePressed()
    {
        Dispatcher.BeginInvoke(() => SetEmergencyDisabled(true));
    }

    private void SetEmergencyDisabled(bool disabled)
    {
        _emergencyDisabled = disabled;

        if (disabled)
        {
            if (_mouseHook is not null)
            {
                _mouseHook.IsArmed = false;
                _mouseHook.ForceSuppressAll = false;
                _mouseHook.NotifyContactState(false, 0);
            }

            if (_engine is not null)
            {
                lock (_engineLock)
                {
                    _engine.SetMode(OperatingMode.Normal, Environment.TickCount64, ModeChangeReason.EmergencyDisable);
                }
            }

            _hotkeys?.SetEscapeActive(false);
            _overlayWindow?.HideImmediately();
            _hudWindow?.HideImmediately();
            UpdateTrayState(OperatingMode.Normal);
            ShowBalloon("TrackDeck Disabled", "Emergency disable engaged (Ctrl+Alt+Shift+T). Re-enable from tray menu.", ToolTipIcon.Warning);
        }
        else
        {
            UpdateTrayState(OperatingMode.Normal);
            ShowBalloon("TrackDeck Re-enabled", $"Ready. Four-finger tap or {_config.Activation.ToggleHotkey} to activate.", ToolTipIcon.Info);
        }
    }

    private void ToggleActiveMode(ModeChangeReason reason)
    {
        if (_emergencyDisabled || _engine is null)
            return;

        EngineOutput output;
        lock (_engineLock)
        {
            output = _engine.ToggleMode(Environment.TickCount64, reason);
        }
        ApplyEngineOutput(output);
    }

    private void ReloadConfig()
    {
        var (loaded, warning) = ConfigStore.Load(_configPath);
        _config = loaded;
        lock (_engineLock)
        {
            _engine?.UpdateConfig(_config);
            _recognizer?.ReloadCustomTemplates(_config.Shapes);
        }
        _hotkeys?.UpdateToggleHotkey(_config.Activation.ToggleHotkey);
        _overlayWindow?.Configure(_config.Overlay, _padWidthMm, _padHeightMm);
        _hudWindow?.SetLiquidGlassMode(_config.Overlay.LiquidGlassUi);
        if (_edgesAlwaysOnItem is not null)
            _edgesAlwaysOnItem.Checked = _config.Activation.EdgesAlwaysOn;
        if (_showOverlayItem is not null)
            _showOverlayItem.Checked = _config.Overlay.ShowOnFourFingerTap;
        if (_liquidGlassItem is not null)
            _liquidGlassItem.Checked = _config.Overlay.LiquidGlassUi;

        ShowBalloon("TrackDeck", warning ?? "Config reloaded.", warning is null ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    private void UpdateTrayState(OperatingMode mode)
    {
        if (_notifyIcon is null)
            return;

        if (_emergencyDisabled)
        {
            _notifyIcon.Icon = _iconDisabled;
            _notifyIcon.Text = "TrackDeck — Disabled";
            if (_toggleActiveItem is not null)
            {
                _toggleActiveItem.Text = "Activate TrackDeck";
                _toggleActiveItem.Enabled = false;
            }
            if (_emergencyItem is not null)
                _emergencyItem.Text = "Re-enable TrackDeck";
            return;
        }

        if (_toggleActiveItem is not null)
        {
            _toggleActiveItem.Enabled = true;
            _toggleActiveItem.Text = mode == OperatingMode.Active ? "Deactivate TrackDeck" : "Activate TrackDeck";
        }
        if (_emergencyItem is not null)
            _emergencyItem.Text = "Emergency Disable (Ctrl+Alt+Shift+T)";

        _notifyIcon.Icon = mode == OperatingMode.Active ? _iconActive : _iconNormal;
        _notifyIcon.Text = mode == OperatingMode.Active ? "TrackDeck — ACTIVE" : "TrackDeck — Normal";
    }

    private void ShowBalloon(string title, string message, ToolTipIcon icon)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(2500, title, message, icon);
        });
    }

    private static string Capitalize(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    protected override void OnExit(ExitEventArgs e)
    {
        SafeCleanup();
        base.OnExit(e);
    }

    private void SafeCleanup()
    {
        if (_shuttingDown)
            return;
        _shuttingDown = true;

        _idleTimer?.Stop();
        _hotkeys?.Dispose();
        _rawInput?.Dispose();
        _mouseHook?.Dispose();
        _dispatcher?.Dispose();

        _settingsWindow?.Close();
        _settingsWindow = null;
        _overlayWindow?.Close();
        _overlayWindow = null;
        _hudWindow?.Close();
        _hudWindow = null;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _iconNormal?.Dispose();
        _iconActive?.Dispose();
        _iconDisabled?.Dispose();

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }
}
