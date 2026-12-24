using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TrackDeck.Core;
using TrackDeck.Core.Shapes;
using TrackDeck.Windows;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace TrackDeck.App;

public partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly TrackDeckConfig _working;
    private bool _suppressUiEvents;

    private ZoneConfig? _selectedZone;
    private ShapeConfig? _selectedShape;
    private string? _selectedShapeName;

    // Zone canvas drag/resize state
    private enum DragMode { None, Move, ResizeL, ResizeR, ResizeT, ResizeB, ResizeTL, ResizeTR, ResizeBL, ResizeBR }
    private DragMode _dragMode = DragMode.None;
    private Point _dragStartPx;
    private NormalizedRect _dragStartRect;

    // Custom shape recording state
    private readonly List<List<ShapeSamplePoint>> _recordedSamples = [];
    private readonly List<ShapeSamplePoint> _activeMouseStroke = [];
    private bool _mouseDrawingSample;

    private ActionEditorControl _tapEditor;
    private ActionEditorControl _slideUpEditor;
    private ActionEditorControl _slideDownEditor;
    private ActionEditorControl _shapeEditor;
    private KeyChordRecorderControl _toggleHotkeyRecorder;

    private static readonly Brush SlideFill = new SolidColorBrush(Color.FromArgb(65, 56, 189, 248));
    private static readonly Brush SlideBorder = new SolidColorBrush(Color.FromRgb(56, 189, 248));
    private static readonly Brush TapFill = new SolidColorBrush(Color.FromArgb(65, 167, 139, 250));
    private static readonly Brush TapBorder = new SolidColorBrush(Color.FromRgb(167, 139, 250));
    private static readonly Brush SelectedBorder = new SolidColorBrush(Color.FromRgb(26, 209, 138));
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));

    public SettingsWindow(App app, TrackDeckConfig sourceConfig)
    {
        _app = app;
        // Deep clone via JSON so Cancel never mutates live config.
        string json = JsonSerializer.Serialize(sourceConfig, ConfigStore.JsonOptions);
        _working = JsonSerializer.Deserialize<TrackDeckConfig>(json, ConfigStore.JsonOptions) ?? TrackDeckConfig.CreateDefault();
        _working.Activation ??= new ActivationConfig();
        _working.Zones ??= [];
        _working.Shapes ??= [];
        _working.ShapeRecognition ??= new ShapeRecognitionConfig();
        _working.Overlay ??= new OverlayConfig();

        InitializeComponent();
        ConfigPathText.Text = app.ConfigPath;

        _tapEditor = new ActionEditorControl();
        _slideUpEditor = new ActionEditorControl();
        _slideDownEditor = new ActionEditorControl();
        _shapeEditor = new ActionEditorControl();
        _toggleHotkeyRecorder = new KeyChordRecorderControl();

        TapActionHost.Content = _tapEditor.Root;
        SlideUpActionHost.Content = _slideUpEditor.Root;
        SlideDownActionHost.Content = _slideDownEditor.Root;
        ShapeActionHost.Content = _shapeEditor.Root;
        ToggleHotkeyHost.Content = _toggleHotkeyRecorder.Root;

        _tapEditor.Changed += () => { if (_selectedZone is not null) { _selectedZone.Action = _tapEditor.GetAction(); RedrawZoneCanvas(); } };
        _slideUpEditor.Changed += () => { if (_selectedZone is not null) _selectedZone.Up = _slideUpEditor.GetAction(); };
        _slideDownEditor.Changed += () => { if (_selectedZone is not null) _selectedZone.Down = _slideDownEditor.GetAction(); };
        _shapeEditor.Changed += SaveCurrentShapeActionBinding;

        PopulateGeneralTab();
        PopulateShapesTab();
        if (_working.Zones.Count > 0)
            SelectZone(_working.Zones[0]);

        SourceInitialized += (_, _) => ApplyVisualTheme(_working.Overlay.LiquidGlassUi);
        Closed += (_, _) => _app.SetStrokeRecorder(null);
    }

    private void ApplyVisualTheme(bool acrylic)
    {
        OverlayWindowHelper.ApplyWindowChromeGlass(this, acrylic);
        AmbientOrbsLayer.Visibility = Visibility.Collapsed;

        // Fully transparent over Windows 11 Acrylic so background colors adapt dynamically!
        RootGrid.Background = acrylic
            ? Brushes.Transparent
            : new SolidColorBrush(Color.FromRgb(18, 22, 30));

        var cardBg = new SolidColorBrush(acrylic
            ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
            : Color.FromRgb(26, 32, 44));
        var cardBorder = new SolidColorBrush(acrylic
            ? Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

        foreach (var card in new[] { PadCardBorder, InspectorCardBorder, ShapesListCard, ShapesDetailCard, ActivationCard, AppearanceCard })
        {
            card.Background = cardBg;
            card.BorderBrush = cardBorder;
        }

        RedrawZoneCanvas();
    }

    private void LiquidGlassToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents)
            return;
        _working.Overlay.LiquidGlassUi = LiquidGlassUiBox.IsChecked == true;
        ApplyVisualTheme(_working.Overlay.LiquidGlassUi);
    }

    private void PopulateGeneralTab()
    {
        _suppressUiEvents = true;
        FourFingerTapBox.IsChecked = _working.Activation.FourFingerTap;
        ShowOverlayOnActivateBox.IsChecked = _working.Overlay.ShowOnFourFingerTap;
        EdgesAlwaysOnBox.IsChecked = _working.Activation.EdgesAlwaysOn;
        StartAtStartupBox.IsChecked = StartupManager.IsEnabled();
        LiquidGlassUiBox.IsChecked = _working.Overlay.LiquidGlassUi;
        IdleTimeoutBox.Text = _working.Activation.IdleTimeoutSec.ToString(CultureInfo.InvariantCulture);
        _toggleHotkeyRecorder.SetChord(_working.Activation.ToggleHotkey);

        ScoreThresholdBox.Text = _working.ShapeRecognition.ScoreThreshold.ToString("0.00", CultureInfo.InvariantCulture);
        MinStrokeLengthBox.Text = _working.ShapeRecognition.MinStrokeLengthMm.ToString("0.#", CultureInfo.InvariantCulture);

        string pos = (_working.Overlay.Position ?? "bottom_center").ToLowerInvariant();
        foreach (ComboBoxItem item in OverlayPositionBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), pos, StringComparison.OrdinalIgnoreCase))
            {
                OverlayPositionBox.SelectedItem = item;
                break;
            }
        }
        if (OverlayPositionBox.SelectedItem is null)
            OverlayPositionBox.SelectedIndex = 0;

        OverlayWidthSlider.Value = Math.Clamp(_working.Overlay.WidthPx, 220, 560);
        OverlayOpacitySlider.Value = Math.Clamp(_working.Overlay.Opacity, 0.35, 1.0);
        UpdateOverlayLabels();
        _suppressUiEvents = false;
    }

    private void UpdateOverlayLabels()
    {
        OverlayWidthLabel.Text = $"{Math.Round(OverlayWidthSlider.Value)} px";
        OverlayOpacityLabel.Text = $"{Math.Round(OverlayOpacitySlider.Value * 100)}%";
    }

    private void OverlaySliders_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayWidthLabel is null || OverlayOpacityLabel is null)
            return;
        UpdateOverlayLabels();
    }

    // =========================================================================
    // ZONES EDITOR
    // =========================================================================

    private void PadPreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double availW = Math.Max(100, PadPreviewHost.ActualWidth - 4);
        double availH = Math.Max(80, PadPreviewHost.ActualHeight - 4);
        double aspect = _app.PadHeightMm / Math.Max(1.0, _app.PadWidthMm);

        double w = availW;
        double h = w * aspect;
        if (h > availH)
        {
            h = availH;
            w = h / aspect;
        }

        PadSurfaceBorder.Width = w;
        PadSurfaceBorder.Height = h;
        ZoneCanvas.Width = w;
        ZoneCanvas.Height = h;
        RedrawZoneCanvas();
    }

    private void RedrawZoneCanvas()
    {
        double w = ZoneCanvas.ActualWidth > 10 ? ZoneCanvas.ActualWidth : ZoneCanvas.Width;
        double h = ZoneCanvas.ActualHeight > 10 ? ZoneCanvas.ActualHeight : ZoneCanvas.Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w < 20 || h < 20)
            return;

        ZoneCanvas.Children.Clear();

        bool glass = _working.Overlay.LiquidGlassUi;

        foreach (var zone in _working.Zones.OrderBy(z => z.Priority))
        {
            bool selected = ReferenceEquals(zone, _selectedZone);
            double x = zone.Rect.X * w;
            double y = zone.Rect.Y * h;
            double zw = Math.Max(8, zone.Rect.Width * w);
            double zh = Math.Max(8, zone.Rect.Height * h);
            Color accent = GetPreviewZoneColor(zone);

            var rect = new Rectangle
            {
                Width = zw,
                Height = zh,
                RadiusX = 0,
                RadiusY = 0,
                Fill = zone.Trigger == ZoneTrigger.Slide ? SlideFill : TapFill,
                Stroke = selected ? SelectedBorder : (zone.Trigger == ZoneTrigger.Slide ? SlideBorder : TapBorder),
                StrokeThickness = selected ? 2.2 : 1.0
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            ZoneCanvas.Children.Add(rect);

            var label = new TextBlock
            {
                Text = zone.DisplayLabel,
                Foreground = LabelBrush,
                FontSize = 11,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            if (zone.Trigger == ZoneTrigger.Slide && zone.Axis == SlideAxis.Vertical && zw < zh * 0.45)
            {
                label.RenderTransformOrigin = new Point(0.5, 0.5);
                label.RenderTransform = new RotateTransform(-90);
                label.Width = Math.Max(12, zh - 8);
                label.Measure(new System.Windows.Size(label.Width, 20));
                Canvas.SetLeft(label, x + (zw - label.Width) / 2.0);
                Canvas.SetTop(label, y + (zh - label.DesiredSize.Height) / 2.0);
            }
            else
            {
                label.Width = Math.Max(12, zw - 8);
                label.Measure(new System.Windows.Size(label.Width, zh));
                Canvas.SetLeft(label, x + 4);
                Canvas.SetTop(label, y + (zh - label.DesiredSize.Height) / 2.0);
            }
            ZoneCanvas.Children.Add(label);

            if (selected)
                DrawHandles(x, y, zw, zh);
        }
    }

    private void DrawHandles(double x, double y, double w, double h)
    {
        const double s = 8;
        Point[] pts =
        [
            new(x, y), new(x + w / 2, y), new(x + w, y),
            new(x, y + h / 2), new(x + w, y + h / 2),
            new(x, y + h), new(x + w / 2, y + h), new(x + w, y + h)
        ];

        foreach (var pt in pts)
        {
            var handle = new Rectangle
            {
                Width = s,
                Height = s,
                Fill = SelectedBorder,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                RadiusX = 2,
                RadiusY = 2
            };
            Canvas.SetLeft(handle, pt.X - s / 2);
            Canvas.SetTop(handle, pt.Y - s / 2);
            ZoneCanvas.Children.Add(handle);
        }
    }

    private void SelectZone(ZoneConfig? zone)
    {
        _selectedZone = zone;
        ZoneEditorPanel.IsEnabled = zone is not null;

        _suppressUiEvents = true;
        if (zone is not null)
        {
            ZoneLabelBox.Text = zone.Label ?? string.Empty;
            ZoneIdBox.Text = zone.Id;
            ZonePriorityBox.Text = zone.Priority.ToString(CultureInfo.InvariantCulture);
            ZoneTriggerBox.SelectedIndex = zone.Trigger == ZoneTrigger.Slide ? 0 : 1;
            ZoneAxisBox.SelectedIndex = (zone.Axis ?? SlideAxis.Vertical) == SlideAxis.Vertical ? 0 : 1;
            ZoneStepMmBox.Text = (zone.StepMm ?? 4).ToString("0.#", CultureInfo.InvariantCulture);
            ZoneRectReadout.Text = $"Rect: [{zone.Rect.X:F2}, {zone.Rect.Y:F2}, {zone.Rect.Width:F2}, {zone.Rect.Height:F2}]";

            _tapEditor.SetAction(zone.Action ?? new ActionConfig { Type = "none" });
            _slideUpEditor.SetAction(zone.Up ?? new ActionConfig { Type = "none" });
            _slideDownEditor.SetAction(zone.Down ?? new ActionConfig { Type = "none" });
            UpdateTriggerVisibility(zone);
        }
        else
        {
            ZoneLabelBox.Text = "";
            ZoneIdBox.Text = "";
            ZonePriorityBox.Text = "";
            ZoneRectReadout.Text = "";
        }
        _suppressUiEvents = false;
        RedrawZoneCanvas();
    }

    private void UpdateTriggerVisibility(ZoneConfig zone)
    {
        bool isSlide = zone.Trigger == ZoneTrigger.Slide;
        SlideAxisPanel.Visibility = isSlide ? Visibility.Visible : Visibility.Collapsed;
        SlideStepPanel.Visibility = isSlide ? Visibility.Visible : Visibility.Collapsed;
        SlideActionsCard.Visibility = isSlide ? Visibility.Visible : Visibility.Collapsed;
        TapActionCard.Visibility = isSlide ? Visibility.Collapsed : Visibility.Visible;

        if (isSlide)
        {
            bool vert = (zone.Axis ?? SlideAxis.Vertical) == SlideAxis.Vertical;
            SlideUpHeader.Text = vert ? "Slide Up Action" : "Slide Right Action";
            SlideDownHeader.Text = vert ? "Slide Down Action" : "Slide Left Action";
        }
    }

    private void ZoneTrigger_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _selectedZone is null)
            return;

        _selectedZone.Trigger = ZoneTriggerBox.SelectedIndex == 0 ? ZoneTrigger.Slide : ZoneTrigger.Tap;
        if (_selectedZone.Trigger == ZoneTrigger.Slide)
        {
            _selectedZone.Axis ??= SlideAxis.Vertical;
            _selectedZone.StepMm ??= 4;
            _selectedZone.Up ??= new ActionConfig { Type = "volume", Delta = 3 };
            _selectedZone.Down ??= new ActionConfig { Type = "volume", Delta = -3 };
            _slideUpEditor.SetAction(_selectedZone.Up);
            _slideDownEditor.SetAction(_selectedZone.Down);
        }
        else
        {
            _selectedZone.Action ??= new ActionConfig { Type = "keys", Chord = "Win+Shift+S", ExitActiveBefore = true };
            _tapEditor.SetAction(_selectedZone.Action);
        }

        UpdateTriggerVisibility(_selectedZone);
        RedrawZoneCanvas();
    }

    private void ZoneProperty_Changed(object sender, EventArgs e)
    {
        if (_suppressUiEvents || _selectedZone is null)
            return;

        _selectedZone.Label = ZoneLabelBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(ZoneIdBox.Text))
            _selectedZone.Id = ZoneIdBox.Text.Trim();
        if (int.TryParse(ZonePriorityBox.Text, out int prio))
            _selectedZone.Priority = prio;
        _selectedZone.Axis = ZoneAxisBox.SelectedIndex == 0 ? SlideAxis.Vertical : SlideAxis.Horizontal;
        if (double.TryParse(ZoneStepMmBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double step) && step >= 0.5)
            _selectedZone.StepMm = step;

        UpdateTriggerVisibility(_selectedZone);
        RedrawZoneCanvas();
    }

    private void AddZone_Click(object sender, RoutedEventArgs e)
    {
        var z = new ZoneConfig
        {
            Id = $"zone_{_working.Zones.Count + 1}",
            Label = $"Button {_working.Zones.Count + 1}",
            Rect = new NormalizedRect(0.35, 0.35, 0.30, 0.20),
            Priority = 3,
            Trigger = ZoneTrigger.Tap,
            Action = new ActionConfig { Type = "keys", Chord = "Ctrl+C" }
        };
        _working.Zones.Add(z);
        SelectZone(z);
    }

    private void DeleteZone_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZone is null)
            return;
        _working.Zones.Remove(_selectedZone);
        SelectZone(_working.Zones.FirstOrDefault());
    }

    private void SplitZone_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZone is null)
            return;

        if (!int.TryParse(SplitCountBox.Text, out int n) || n < 2 || n > 8)
        {
            MessageBox.Show("Enter a split count between 2 and 8.", "Split Zone", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool horizontal = SplitOrientationBox.SelectedIndex == 0;
        var orig = _selectedZone;
        int insertIndex = _working.Zones.IndexOf(orig);
        _working.Zones.Remove(orig);

        var created = new List<ZoneConfig>(n);
        for (int i = 0; i < n; i++)
        {
            var r = horizontal
                ? new NormalizedRect(orig.Rect.X + orig.Rect.Width * i / n, orig.Rect.Y, orig.Rect.Width / n, orig.Rect.Height)
                : new NormalizedRect(orig.Rect.X, orig.Rect.Y + orig.Rect.Height * i / n, orig.Rect.Width, orig.Rect.Height / n);

            var part = orig.Clone();
            part.Id = $"{orig.Id}_{i + 1}";
            part.Label = $"{orig.DisplayLabel} {i + 1}";
            part.Rect = r.Clamped();
            created.Add(part);
        }

        _working.Zones.InsertRange(Math.Max(0, insertIndex), created);
        SelectZone(created[0]);
    }

    private void ZoneCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(ZoneCanvas);
        double w = ZoneCanvas.ActualWidth;
        double h = ZoneCanvas.ActualHeight;
        if (w < 10 || h < 10)
            return;

        // First test resize handles on the currently selected zone.
        if (_selectedZone is not null)
        {
            var mode = HitTestHandle(_selectedZone.Rect, pos, w, h);
            if (mode != DragMode.None)
            {
                _dragMode = mode;
                _dragStartPx = pos;
                _dragStartRect = _selectedZone.Rect;
                ZoneCanvas.CaptureMouse();
                return;
            }
        }

        // Hit test zones by highest priority.
        double nx = pos.X / w;
        double ny = pos.Y / h;
        var hit = ZoneHitTester.HitTest(_working.Zones, nx, ny).FirstOrDefault();
        SelectZone(hit);

        if (hit is not null)
        {
            _dragMode = DragMode.Move;
            _dragStartPx = pos;
            _dragStartRect = hit.Rect;
            ZoneCanvas.CaptureMouse();
        }
    }

    private void ZoneCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(ZoneCanvas);
        double w = ZoneCanvas.ActualWidth;
        double h = ZoneCanvas.ActualHeight;
        if (w < 10 || h < 10)
            return;

        if (_dragMode == DragMode.None || _selectedZone is null)
        {
            if (_selectedZone is not null)
            {
                ZoneCanvas.Cursor = HitTestHandle(_selectedZone.Rect, pos, w, h) switch
                {
                    DragMode.ResizeL or DragMode.ResizeR => System.Windows.Input.Cursors.SizeWE,
                    DragMode.ResizeT or DragMode.ResizeB => System.Windows.Input.Cursors.SizeNS,
                    DragMode.ResizeTL or DragMode.ResizeBR => System.Windows.Input.Cursors.SizeNWSE,
                    DragMode.ResizeTR or DragMode.ResizeBL => System.Windows.Input.Cursors.SizeNESW,
                    _ => _selectedZone.Rect.Contains(pos.X / w, pos.Y / h) ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow
                };
            }
            return;
        }

        double dx = (pos.X - _dragStartPx.X) / w;
        double dy = (pos.Y - _dragStartPx.Y) / h;
        const double minSize = 0.04;

        double x = _dragStartRect.X;
        double y = _dragStartRect.Y;
        double rw = _dragStartRect.Width;
        double rh = _dragStartRect.Height;

        switch (_dragMode)
        {
            case DragMode.Move:
                x = Snap(Math.Clamp(_dragStartRect.X + dx, 0, 1 - rw));
                y = Snap(Math.Clamp(_dragStartRect.Y + dy, 0, 1 - rh));
                break;
            case DragMode.ResizeL or DragMode.ResizeTL or DragMode.ResizeBL:
                double newLeft = Snap(Math.Clamp(_dragStartRect.X + dx, 0, _dragStartRect.Right - minSize));
                rw = _dragStartRect.Right - newLeft;
                x = newLeft;
                break;
        }

        switch (_dragMode)
        {
            case DragMode.ResizeR or DragMode.ResizeTR or DragMode.ResizeBR:
                rw = Snap(Math.Clamp(_dragStartRect.Width + dx, minSize, 1 - _dragStartRect.X));
                break;
        }

        switch (_dragMode)
        {
            case DragMode.ResizeT or DragMode.ResizeTL or DragMode.ResizeTR:
                double newTop = Snap(Math.Clamp(_dragStartRect.Y + dy, 0, _dragStartRect.Bottom - minSize));
                rh = _dragStartRect.Bottom - newTop;
                y = newTop;
                break;
            case DragMode.ResizeB or DragMode.ResizeBL or DragMode.ResizeBR:
                rh = Snap(Math.Clamp(_dragStartRect.Height + dy, minSize, 1 - _dragStartRect.Y));
                break;
        }

        _selectedZone.Rect = new NormalizedRect(x, y, rw, rh).Clamped();
        ZoneRectReadout.Text = $"Rect: [{_selectedZone.Rect.X:F2}, {_selectedZone.Rect.Y:F2}, {_selectedZone.Rect.Width:F2}, {_selectedZone.Rect.Height:F2}]";
        RedrawZoneCanvas();
    }

    private void ZoneCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode != DragMode.None)
        {
            _dragMode = DragMode.None;
            ZoneCanvas.ReleaseMouseCapture();
        }
    }

    private static DragMode HitTestHandle(NormalizedRect r, Point pt, double w, double h)
    {
        const double tol = 8.0;
        double l = r.X * w, t = r.Y * h, ri = r.Right * w, b = r.Bottom * h;
        bool nearL = Math.Abs(pt.X - l) <= tol;
        bool nearR = Math.Abs(pt.X - ri) <= tol;
        bool nearT = Math.Abs(pt.Y - t) <= tol;
        bool nearB = Math.Abs(pt.Y - b) <= tol;
        bool inX = pt.X >= l - tol && pt.X <= ri + tol;
        bool inY = pt.Y >= t - tol && pt.Y <= b + tol;

        if (nearL && nearT) return DragMode.ResizeTL;
        if (nearR && nearT) return DragMode.ResizeTR;
        if (nearL && nearB) return DragMode.ResizeBL;
        if (nearR && nearB) return DragMode.ResizeBR;
        if (nearL && inY) return DragMode.ResizeL;
        if (nearR && inY) return DragMode.ResizeR;
        if (nearT && inX) return DragMode.ResizeT;
        if (nearB && inX) return DragMode.ResizeB;
        return DragMode.None;
    }

    private static double Snap(double value) => Math.Round(value * 100.0) / 100.0;

    private static Color GetPreviewZoneColor(ZoneConfig z)
    {
        string id = (z.Id ?? "").ToLowerInvariant();
        string lbl = (z.Label ?? "").ToLowerInvariant();
        string type = (z.Trigger == ZoneTrigger.Tap ? z.Action?.Type : z.Up?.Type)?.ToLowerInvariant() ?? "";

        if (id.Contains("bright") || lbl.Contains("bright") || type == "brightness")
            return Color.FromRgb(255, 184, 48);
        if (id.Contains("vol") || lbl.Contains("vol") || type == "volume")
            return Color.FromRgb(58, 163, 255);
        if (id.Contains("shot") || lbl.Contains("screen") || type == "keys")
            return Color.FromRgb(168, 85, 247);
        if (id.Contains("media") || lbl.Contains("play") || type == "media")
            return Color.FromRgb(48, 209, 88);
        if (type == "launch")
            return Color.FromRgb(45, 212, 191);
        return z.Trigger == ZoneTrigger.Slide ? Color.FromRgb(58, 163, 255) : Color.FromRgb(192, 132, 252);
    }

    // =========================================================================
    // SHAPES EDITOR & RECORDER
    // =========================================================================

    private void PopulateShapesTab()
    {
        _suppressUiEvents = true;
        ShapesListBox.Items.Clear();

        foreach (var builtIn in ShapeTemplates.BuiltInNames)
            ShapesListBox.Items.Add(new ShapeListItem(builtIn, $"{builtIn} (built-in)", IsCustom: false));

        foreach (var custom in _working.Shapes.Where(s => s.Samples is { Count: >= 3 }))
        {
            if (ShapeTemplates.BuiltInNames.Any(b => string.Equals(b, custom.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            ShapesListBox.Items.Add(new ShapeListItem(custom.Name, $"{custom.Name} (custom · {custom.Samples!.Count} samples)", IsCustom: true));
        }

        if (ShapesListBox.Items.Count > 0)
            ShapesListBox.SelectedIndex = 0;

        _suppressUiEvents = false;
        UpdateSelectedShapeFromList();
    }

    private sealed record ShapeListItem(string Name, string Display, bool IsCustom)
    {
        public override string ToString() => Display;
    }

    private void ShapesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressUiEvents)
            UpdateSelectedShapeFromList();
    }

    private void UpdateSelectedShapeFromList()
    {
        if (ShapesListBox.SelectedItem is not ShapeListItem item)
        {
            SelectedShapeTitle.Text = "Select a shape";
            SelectedShapeMeta.Text = "";
            _selectedShape = null;
            _selectedShapeName = null;
            return;
        }

        _selectedShapeName = item.Name;
        _selectedShape = _working.Shapes.FirstOrDefault(s => string.Equals(s.Name, item.Name, StringComparison.OrdinalIgnoreCase));

        SelectedShapeTitle.Text = item.Name;
        SelectedShapeMeta.Text = item.IsCustom
            ? $"Custom template ({_selectedShape?.Samples?.Count ?? 0} samples)"
            : "Built-in template";

        _suppressUiEvents = true;
        _shapeEditor.SetAction(_selectedShape?.Action ?? new ActionConfig { Type = "none" });
        _suppressUiEvents = false;
    }

    private void SaveCurrentShapeActionBinding()
    {
        if (_suppressUiEvents || string.IsNullOrWhiteSpace(_selectedShapeName))
            return;

        var action = _shapeEditor.GetAction();
        if (_selectedShape is null)
        {
            _selectedShape = new ShapeConfig { Name = _selectedShapeName, Action = action };
            _working.Shapes.Add(_selectedShape);
        }
        else
        {
            _selectedShape.Action = action;
        }
    }

    private void RecognitionSettings_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents)
            return;
        if (double.TryParse(ScoreThresholdBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double score))
            _working.ShapeRecognition.ScoreThreshold = Math.Clamp(score, 0.50, 0.95);
        if (double.TryParse(MinStrokeLengthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double len))
            _working.ShapeRecognition.MinStrokeLengthMm = Math.Clamp(len, 5.0, 200.0);
    }

    private void NewCustomShape_Click(object sender, RoutedEventArgs e)
    {
        _recordedSamples.Clear();
        RecordCanvas.Children.Clear();
        UpdateSampleCount();
        RecorderPanel.Visibility = Visibility.Visible;

        _app.SetStrokeRecorder(stroke =>
        {
            if (stroke.PathLengthMm < 15.0 || stroke.Points.Count < 4)
                return;

            var sample = stroke.Points.Select(p => new ShapeSamplePoint { X = p.XMm, Y = p.YMm }).ToList();
            _recordedSamples.Add(sample);
            RenderRecordedSampleOverlay(sample);
            UpdateSampleCount();
        });
    }

    private void DeleteCustomShape_Click(object sender, RoutedEventArgs e)
    {
        if (ShapesListBox.SelectedItem is not ShapeListItem { IsCustom: true } item)
        {
            MessageBox.Show("Select a custom shape to delete. Built-in shapes can be set to None instead.", "Shapes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _working.Shapes.RemoveAll(s => string.Equals(s.Name, item.Name, StringComparison.OrdinalIgnoreCase));
        PopulateShapesTab();
    }

    private void RecordCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mouseDrawingSample = true;
        _activeMouseStroke.Clear();
        var p = e.GetPosition(RecordCanvas);
        _activeMouseStroke.Add(new ShapeSamplePoint { X = p.X, Y = p.Y });
        RecordCanvas.CaptureMouse();
    }

    private void RecordCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_mouseDrawingSample)
            return;
        var p = e.GetPosition(RecordCanvas);
        _activeMouseStroke.Add(new ShapeSamplePoint { X = p.X, Y = p.Y });
        RedrawActiveMouseStroke();
    }

    private void RecordCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mouseDrawingSample)
            return;
        _mouseDrawingSample = false;
        RecordCanvas.ReleaseMouseCapture();

        if (_activeMouseStroke.Count >= 4)
        {
            _recordedSamples.Add(new List<ShapeSamplePoint>(_activeMouseStroke));
            RenderRecordedSampleOverlay(_activeMouseStroke);
            UpdateSampleCount();
        }
        _activeMouseStroke.Clear();
    }

    private void RedrawActiveMouseStroke()
    {
        const string activeTag = "active_stroke";
        for (int i = RecordCanvas.Children.Count - 1; i >= 0; i--)
        {
            if (RecordCanvas.Children[i] is FrameworkElement fe && fe.Tag as string == activeTag)
                RecordCanvas.Children.RemoveAt(i);
        }

        if (_activeMouseStroke.Count < 2)
            return;

        var line = new Polyline
        {
            Tag = activeTag,
            Stroke = SelectedBorder,
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        foreach (var p in _activeMouseStroke)
            line.Points.Add(new Point(p.X, p.Y));
        RecordCanvas.Children.Add(line);
    }

    private void RenderRecordedSampleOverlay(List<ShapeSamplePoint> sample)
    {
        if (sample.Count < 2)
            return;

        double w = RecordCanvas.ActualWidth > 10 ? RecordCanvas.ActualWidth : 400;
        double h = RecordCanvas.ActualHeight > 10 ? RecordCanvas.ActualHeight : 130;

        // Normalize into preview tile based on recorded sample index so all samples remain visible.
        double minX = sample.Min(p => p.X), maxX = sample.Max(p => p.X);
        double minY = sample.Min(p => p.Y), maxY = sample.Max(p => p.Y);
        double span = Math.Max(1.0, Math.Max(maxX - minX, maxY - minY));
        double box = Math.Min(h - 20, 72);
        double scale = box / span;
        int idx = _recordedSamples.Count - 1;
        double offsetX = 16 + (idx % 5) * (box + 16);
        double offsetY = (h - (maxY - minY) * scale) / 2.0;

        var poly = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        foreach (var p in sample)
            poly.Points.Add(new Point(offsetX + (p.X - minX) * scale, offsetY + (p.Y - minY) * scale));
        RecordCanvas.Children.Add(poly);
    }

    private void UpdateSampleCount()
    {
        SampleCountText.Text = $"Samples: {_recordedSamples.Count} / 3";
        SaveCustomShapeBtn.IsEnabled = _recordedSamples.Count >= 3;
    }

    private void ClearSamples_Click(object sender, RoutedEventArgs e)
    {
        _recordedSamples.Clear();
        RecordCanvas.Children.Clear();
        UpdateSampleCount();
    }

    private void SaveCustomShape_Click(object sender, RoutedEventArgs e)
    {
        string name = NewShapeNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("Enter a name for the custom shape.", "Shapes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_recordedSamples.Count < 3)
        {
            MessageBox.Show("Record at least 3 samples before saving.", "Shapes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _working.Shapes.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        _working.Shapes.Add(new ShapeConfig
        {
            Name = name,
            Action = new ActionConfig { Type = "none" },
            Samples = _recordedSamples.Select(s => s.ToList()).ToList()
        });

        _app.SetStrokeRecorder(null);
        RecorderPanel.Visibility = Visibility.Collapsed;
        PopulateShapesTab();
    }

    private void CancelRecord_Click(object sender, RoutedEventArgs e)
    {
        _app.SetStrokeRecorder(null);
        RecorderPanel.Visibility = Visibility.Collapsed;
    }

    // =========================================================================
    // FOOTER / GENERAL
    // =========================================================================

    private void OpenTouchpadSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "ms-settings:devices-touchpad", UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open Windows Touchpad settings: {ex.Message}", "TrackDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var defaults = TrackDeckConfig.CreateDefault();
        defaults.FirstRunCompleted = true;
        _working.Activation = defaults.Activation;
        _working.Zones = defaults.Zones;
        _working.Shapes = defaults.Shapes;
        _working.ShapeRecognition = defaults.ShapeRecognition;
        _working.Overlay = defaults.Overlay;

        PopulateGeneralTab();
        PopulateShapesTab();
        SelectZone(_working.Zones.FirstOrDefault());
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _working.Activation.FourFingerTap = FourFingerTapBox.IsChecked == true;
        _working.Activation.EdgesAlwaysOn = EdgesAlwaysOnBox.IsChecked == true;
        if (int.TryParse(IdleTimeoutBox.Text, out int idle) && idle >= 0)
            _working.Activation.IdleTimeoutSec = idle;
        _working.Activation.ToggleHotkey = _toggleHotkeyRecorder.Chord.Trim();

        if (OverlayPositionBox.SelectedItem is ComboBoxItem posItem)
            _working.Overlay.Position = posItem.Content?.ToString() ?? "bottom_center";
        _working.Overlay.WidthPx = Math.Round(OverlayWidthSlider.Value);
        _working.Overlay.Opacity = Math.Round(OverlayOpacitySlider.Value, 2);
        _working.Overlay.ShowOnFourFingerTap = ShowOverlayOnActivateBox.IsChecked == true;
        _working.Overlay.LiquidGlassUi = LiquidGlassUiBox.IsChecked == true;

        var (ok, err) = StartupManager.SetEnabled(StartAtStartupBox.IsChecked == true);
        if (!ok && err is not null)
            MessageBox.Show($"Could not update startup setting: {err}", "TrackDeck", MessageBoxButton.OK, MessageBoxImage.Warning);

        _app.ApplyUpdatedConfig(_working);
        Close();
    }

    // =========================================================================
    // INTERACTIVE KEY CHORD RECORDER (PRESS KEYS INSTEAD OF TYPING)
    // =========================================================================

    private sealed class KeyChordRecorderControl
    {
        private readonly TextBox _displayBox;
        private readonly Button _recordBtn;
        private readonly Button _clearBtn;
        private bool _recording;
        private bool _winHeld;

        public FrameworkElement Root { get; }
        public string Chord => _displayBox.Text;
        public event Action? Changed;

        public KeyChordRecorderControl()
        {
            _displayBox = new TextBox
            {
                IsReadOnly = true,
                Cursor = System.Windows.Input.Cursors.Hand,
                Margin = new Thickness(0),
                Text = ""
            };
            _displayBox.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!_recording)
                {
                    StartRecording();
                    e.Handled = true;
                }
            };
            _displayBox.PreviewKeyDown += OnPreviewKeyDown;
            _displayBox.PreviewKeyUp += OnPreviewKeyUp;
            _displayBox.LostKeyboardFocus += (_, _) => StopRecording();

            _recordBtn = new Button
            {
                Content = "Record",
                MinWidth = 74,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(6, 0, 0, 0)
            };
            _recordBtn.Click += (_, _) =>
            {
                if (_recording)
                    StopRecording();
                else
                    StartRecording();
            };

            _clearBtn = new Button
            {
                Content = "×",
                Width = 31,
                Padding = new Thickness(0),
                Margin = new Thickness(5, 0, 0, 0),
                ToolTip = "Clear shortcut"
            };
            _clearBtn.Click += (_, _) =>
            {
                StopRecording();
                _displayBox.Text = "";
                Changed?.Invoke();
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(_displayBox, 0);
            Grid.SetColumn(_recordBtn, 1);
            Grid.SetColumn(_clearBtn, 2);

            grid.Children.Add(_displayBox);
            grid.Children.Add(_recordBtn);
            grid.Children.Add(_clearBtn);
            Root = grid;
        }

        public void SetChord(string? chord)
        {
            StopRecording();
            _displayBox.Text = chord ?? "";
        }

        private void StartRecording()
        {
            _recording = true;
            _winHeld = false;
            _recordBtn.Content = "Stop";
            _displayBox.BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            _displayBox.Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252));
            _displayBox.Text = "Press keys...";
            _displayBox.Focus();
            Keyboard.Focus(_displayBox);
        }

        private void StopRecording()
        {
            if (!_recording)
                return;
            _recording = false;
            _winHeld = false;
            _recordBtn.Content = "Record";
            _displayBox.ClearValue(Control.BorderBrushProperty);
            _displayBox.ClearValue(Control.ForegroundProperty);
            if (_displayBox.Text == "Press keys...")
                _displayBox.Text = "";
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_recording)
                return;

            // Always swallow so Alt+F4 / Win+Down / Space don't close or act on SettingsWindow.
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key is Key.LWin or Key.RWin)
            {
                _winHeld = true;
                ShowPreviewModifiers();
                return;
            }

            if (IsModifierKey(key))
            {
                ShowPreviewModifiers();
                return;
            }

            // Allow Escape alone to cancel recording without wiping previous shortcut.
            var mods = Keyboard.Modifiers;
            if (key == Key.Escape && mods == ModifierKeys.None && !_winHeld)
            {
                StopRecording();
                return;
            }

            string? keyToken = MapKeyToToken(key);
            if (keyToken is null)
                return;

            var parts = BuildModifierList(mods, _winHeld);
            parts.Add(keyToken);

            _displayBox.Text = string.Join("+", parts);
            StopRecording();
            Changed?.Invoke();
        }

        private void OnPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (!_recording)
                return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LWin or Key.RWin)
                _winHeld = false;
        }

        private void ShowPreviewModifiers()
        {
            var parts = BuildModifierList(Keyboard.Modifiers, _winHeld);
            _displayBox.Text = parts.Count > 0 ? string.Join("+", parts) + "+..." : "Press keys...";
        }

        private static List<string> BuildModifierList(ModifierKeys mods, bool winHeld)
        {
            var parts = new List<string>(4);
            if (mods.HasFlag(ModifierKeys.Control))
                parts.Add("Ctrl");
            if (mods.HasFlag(ModifierKeys.Alt))
                parts.Add("Alt");
            if (mods.HasFlag(ModifierKeys.Shift))
                parts.Add("Shift");
            if (winHeld || mods.HasFlag(ModifierKeys.Windows) ||
                Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
                parts.Add("Win");
            return parts;
        }

        private static bool IsModifierKey(Key key) => key is
            Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or
            Key.LWin or Key.RWin;

        private static string? MapKeyToToken(Key key)
        {
            if (key is >= Key.A and <= Key.Z)
                return key.ToString();
            if (key is >= Key.D0 and <= Key.D9)
                return ((char)('0' + (key - Key.D0))).ToString();
            if (key is >= Key.F1 and <= Key.F24)
                return key.ToString();

            return key switch
            {
                Key.Return => "Enter",
                Key.Escape => "Esc",
                Key.Space => "Space",
                Key.Tab => "Tab",
                Key.Back => "Backspace",
                Key.Delete => "Delete",
                Key.Insert => "Insert",
                Key.Home => "Home",
                Key.End => "End",
                Key.PageUp => "PageUp",
                Key.PageDown => "PageDown",
                Key.Left => "Left",
                Key.Up => "Up",
                Key.Right => "Right",
                Key.Down => "Down",
                Key.PrintScreen or Key.Snapshot => "PrintScreen",
                _ => null
            };
        }
    }

    // =========================================================================
    // REUSABLE INLINE ACTION EDITOR
    // =========================================================================

    private sealed class ActionEditorControl
    {
        private readonly ComboBox _typeBox;
        private readonly TextBox _valueBox;
        private readonly KeyChordRecorderControl _chordRecorder;
        private readonly TextBox _argsBox;
        private readonly ComboBox _mediaBox;
        private readonly CheckBox _maximizeIfRunningBox;
        private readonly CheckBox _exitBeforeBox;
        private readonly TextBlock _valueLabel;
        private readonly StackPanel _valuePanel;
        private readonly StackPanel _chordPanel;
        private readonly StackPanel _argsPanel;
        private readonly StackPanel _mediaPanel;
        private bool _updating;

        public FrameworkElement Root { get; }
        public event Action? Changed;

        public ActionEditorControl()
        {
            _typeBox = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var t in new[] { "none", "volume", "brightness", "keys", "media", "launch" })
                _typeBox.Items.Add(t);
            _typeBox.SelectionChanged += (_, _) => { if (!_updating) { UpdateFieldVisibility(); Changed?.Invoke(); } };

            _valueLabel = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
            _valueBox = new TextBox { Margin = new Thickness(0, 0, 0, 7) };
            _valueBox.TextChanged += (_, _) => { if (!_updating) Changed?.Invoke(); };
            _valuePanel = new StackPanel();
            _valuePanel.Children.Add(_valueLabel);
            _valuePanel.Children.Add(_valueBox);

            _chordRecorder = new KeyChordRecorderControl();
            _chordRecorder.Changed += () => { if (!_updating) Changed?.Invoke(); };
            _chordPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            _chordPanel.Children.Add(new TextBlock { Text = "Key Chord (click box or Record, then press keys)", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
            _chordPanel.Children.Add(_chordRecorder.Root);

            _argsBox = new TextBox { Margin = new Thickness(0, 0, 0, 7) };
            _argsBox.TextChanged += (_, _) => { if (!_updating) Changed?.Invoke(); };
            _argsPanel = new StackPanel();
            _argsPanel.Children.Add(new TextBlock { Text = "Arguments (optional)", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
            _argsPanel.Children.Add(_argsBox);

            _mediaBox = new ComboBox { Margin = new Thickness(0, 0, 0, 7) };
            foreach (var m in new[] { "play_pause", "next", "previous" })
                _mediaBox.Items.Add(m);
            _mediaBox.SelectionChanged += (_, _) => { if (!_updating) Changed?.Invoke(); };
            _mediaPanel = new StackPanel();
            _mediaPanel.Children.Add(new TextBlock { Text = "Media Command", FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
            _mediaPanel.Children.Add(_mediaBox);

            _maximizeIfRunningBox = new CheckBox
            {
                Content = "If already open, maximize instead of launching new",
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 2)
            };
            _maximizeIfRunningBox.Checked += (_, _) => { if (!_updating) Changed?.Invoke(); };
            _maximizeIfRunningBox.Unchecked += (_, _) => { if (!_updating) Changed?.Invoke(); };

            _exitBeforeBox = new CheckBox
            {
                Content = "Exit & hide overlay before running",
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0)
            };
            _exitBeforeBox.Checked += (_, _) => { if (!_updating) Changed?.Invoke(); };
            _exitBeforeBox.Unchecked += (_, _) => { if (!_updating) Changed?.Invoke(); };

            var panel = new StackPanel { Orientation = Orientation.Vertical };
            panel.Children.Add(_typeBox);
            panel.Children.Add(_valuePanel);
            panel.Children.Add(_chordPanel);
            panel.Children.Add(_argsPanel);
            panel.Children.Add(_mediaPanel);
            panel.Children.Add(_maximizeIfRunningBox);
            panel.Children.Add(_exitBeforeBox);
            Root = panel;
        }

        public void SetAction(ActionConfig cfg)
        {
            _updating = true;
            string type = (cfg.Type ?? "none").ToLowerInvariant();
            _typeBox.SelectedItem = _typeBox.Items.Contains(type) ? type : "none";

            _valueBox.Text = type switch
            {
                "volume" => (cfg.Delta ?? 3).ToString(CultureInfo.InvariantCulture),
                "brightness" => (cfg.Delta ?? 5).ToString(CultureInfo.InvariantCulture),
                "launch" => cfg.Target ?? "",
                _ => ""
            };
            _chordRecorder.SetChord(cfg.Chord ?? "");
            _argsBox.Text = cfg.Arguments ?? "";

            string cmd = (cfg.Command ?? "play_pause").ToLowerInvariant();
            _mediaBox.SelectedItem = _mediaBox.Items.Contains(cmd) ? cmd : "play_pause";
            _maximizeIfRunningBox.IsChecked = cfg.MaximizeIfRunning;
            _exitBeforeBox.IsChecked = cfg.ExitActiveBefore;

            UpdateFieldVisibility();
            _updating = false;
        }

        public ActionConfig GetAction()
        {
            string type = _typeBox.SelectedItem?.ToString() ?? "none";
            var cfg = new ActionConfig
            {
                Type = type,
                ExitActiveBefore = _exitBeforeBox.IsChecked == true,
                MaximizeIfRunning = type == "launch" && _maximizeIfRunningBox.IsChecked == true
            };
            switch (type)
            {
                case "volume":
                case "brightness":
                    cfg.Delta = int.TryParse(_valueBox.Text, out int d) ? d : 3;
                    break;
                case "keys":
                    cfg.Chord = _chordRecorder.Chord.Trim();
                    break;
                case "launch":
                    cfg.Target = _valueBox.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(_argsBox.Text))
                        cfg.Arguments = _argsBox.Text.Trim();
                    break;
                case "media":
                    cfg.Command = _mediaBox.SelectedItem?.ToString() ?? "play_pause";
                    break;
            }
            return cfg;
        }

        private void UpdateFieldVisibility()
        {
            string type = _typeBox.SelectedItem?.ToString() ?? "none";
            _valuePanel.Visibility = type is "volume" or "brightness" or "launch" ? Visibility.Visible : Visibility.Collapsed;
            _chordPanel.Visibility = type == "keys" ? Visibility.Visible : Visibility.Collapsed;
            _argsPanel.Visibility = type == "launch" ? Visibility.Visible : Visibility.Collapsed;
            _mediaPanel.Visibility = type == "media" ? Visibility.Visible : Visibility.Collapsed;
            _maximizeIfRunningBox.Visibility = type == "launch" ? Visibility.Visible : Visibility.Collapsed;
            _exitBeforeBox.Visibility = type is "keys" or "launch" ? Visibility.Visible : Visibility.Collapsed;

            _valueLabel.Text = type switch
            {
                "volume" => "Delta (% e.g. +3 or -3)",
                "brightness" => "Delta (% e.g. +5 or -5)",
                "launch" => "Target Path / App (e.g. chrome.exe)",
                _ => "Value"
            };
        }
    }
}
