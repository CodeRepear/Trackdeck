using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TrackDeck.Core;
using TrackDeck.Windows.Actions;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace TrackDeck.App;

public sealed record OverlaySnapshot(
    IReadOnlyList<ZoneConfig> Zones,
    IReadOnlyList<TouchContact> Contacts,
    IReadOnlyList<TouchPoint> Stroke,
    string? ActiveZoneId);

/// <summary>
/// Minimal, headerless Windows 11 Acrylic overlay that genuinely blurs and adapts to the
/// colors behind the window (zero fixed tint color, zero CopyFromScreen, zero CPU loops).
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _feedbackTimer;
    private readonly DispatcherTimer _fadeTimer;

    private double _padWidthMm = 122.0;
    private double _padHeightMm = 77.0;
    private OverlayConfig _overlayConfig = new();
    private OverlaySnapshot? _latestSnapshot;

    private double _fadeProgress; // 0..1
    private double _fadeTarget;
    private bool _hideWhenZero;

    public bool IsOverlayShowing => IsVisible && !_hideWhenZero;

    private static readonly Geometry SunIcon = Geometry.Parse(
        "M12,8 A4,4 0 1 1 11.99,8 Z " +
        "M12,2 L12,4.5 M12,19.5 L12,22 M2,12 L4.5,12 M19.5,12 L22,12 " +
        "M4.9,4.9 L6.7,6.7 M17.3,17.3 L19.1,19.1 M19.1,4.9 L17.3,6.7 M6.7,17.3 L4.9,19.1");
    private static readonly Geometry VolumeIcon = Geometry.Parse(
        "M4,9 L8,9 L13,5 L13,19 L8,15 L4,15 Z M16.2,8.8 A4.5,4.5 0 0 1 16.2,15.2 M18.8,6.2 A8,8 0 0 1 18.8,17.8");
    private static readonly Geometry VolumeMuteIcon = Geometry.Parse(
        "M4,9 L8,9 L13,5 L13,19 L8,15 L4,15 Z M16.5,9.5 L21,14 M21,9.5 L16.5,14");
    private static readonly Geometry MediaIcon = Geometry.Parse(
        "M6,6 L14,12 L6,18 Z M16.5,6 L16.5,18 M19.5,6 L19.5,18");
    private static readonly Geometry KeysIcon = Geometry.Parse(
        "M3,7 L21,7 L21,17 L3,17 Z M6.5,10.5 L8,10.5 M11,10.5 L13,10.5 M16,10.5 L17.5,10.5 M7.5,14 L16.5,14");
    private static readonly Geometry LaunchIcon = Geometry.Parse("M6,18 L18,6 M11,6 L18,6 L18,13");
    private static readonly Geometry ShapeIcon = Geometry.Parse("M12,3 L14.5,9.5 L21,12 L14.5,14.5 L12,21 L9.5,14.5 L3,12 L9.5,9.5 Z");
    private static readonly Geometry ErrorIcon = Geometry.Parse("M12,3 L21,19 L3,19 Z M12,9 L12,13.5 M12,16.5 L12,16.6");

    // Neutral frosted glass tiles (transparent white so adapted background colors shine right through!)
    private static readonly Brush GlassTileFill = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GlassTileActiveFill = Freeze(new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GlassTileBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush GlassTileActiveBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)));

    // Flat dark fallback (when Acrylic glass UI toggle is OFF)
    private static readonly Brush FlatRootBrush = Freeze(new SolidColorBrush(Color.FromRgb(22, 24, 30)));
    private static readonly Brush FlatTileFill = Freeze(new SolidColorBrush(Color.FromArgb(46, 56, 189, 248)));
    private static readonly Brush FlatTileActiveFill = Freeze(new SolidColorBrush(Color.FromArgb(105, 74, 222, 128)));
    private static readonly Brush FlatTileBorder = Freeze(new SolidColorBrush(Color.FromArgb(120, 148, 163, 184)));
    private static readonly Brush FlatTileActiveBorder = Freeze(new SolidColorBrush(Color.FromArgb(220, 74, 222, 128)));

    private static readonly Brush SliderRailBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush SliderFillWhiteBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush SliderFillMintBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)));
    private static readonly Brush KnobFillBrush = Brushes.White;
    private static readonly Brush KnobStrokeBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)));
    private static readonly Brush FingerFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush FingerHaloBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush StrokeBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)));

    public OverlayWindow()
    {
        InitializeComponent();

        _feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1250) };
        _feedbackTimer.Tick += (_, _) => FadeOutCenterFeedback();

        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _fadeTimer.Tick += FadeTimer_Tick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayWindowHelper.MakeClickThroughNoActivate(this);
        OverlayWindowHelper.TryExcludeFromCapture(this);
        ApplyThemeMode();
    }

    public void Configure(OverlayConfig config, double padWidthMm, double padHeightMm)
    {
        _overlayConfig = config;
        if (padWidthMm > 10 && padHeightMm > 10)
        {
            _padWidthMm = padWidthMm;
            _padHeightMm = padHeightMm;
        }

        ApplyThemeMode();

        if (IsVisible)
            PositionOnCursorMonitor();
    }

    private double TargetTintAlpha => Math.Clamp((1.0 - Math.Clamp(_overlayConfig.Opacity, 0.35, 1.0)) * 0.4 + 0.22, 0.16, 0.55);

    private void ApplyThemeMode()
    {
        bool acrylic = _overlayConfig.LiquidGlassUi;
        OverlayWindowHelper.ApplyOverlayAcrylic(this, acrylic, acrylic ? TargetTintAlpha * Math.Max(0.15, _fadeProgress) : 0.0);

        // Fully transparent in Acrylic mode — zero self-color, adapts 100% to apps behind it!
        RootGrid.Background = acrylic ? Brushes.Transparent : FlatRootBrush;
        OuterBorder.BorderBrush = acrylic
            ? Freeze(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)))
            : Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x38, 0xBD, 0xF8)));
        CenterFeedbackCard.Background = acrylic
            ? Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)))
            : Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x24, 0x30)));

        if (_latestSnapshot is not null)
            RenderSnapshot(_latestSnapshot);
    }

    public void ShowOverlay(OverlaySnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        _hideWhenZero = false;
        ClearCenterFeedback();

        if (!IsVisible)
        {
            _fadeProgress = 0.0;
            RootGrid.Opacity = 0.0;
            PositionOnCursorMonitor();
            Show();
        }
        else
        {
            PositionOnCursorMonitor();
        }

        ApplyThemeMode();
        RenderSnapshot(snapshot);

        _fadeTarget = 1.0;
        _fadeTimer.Start();
    }

    public void UpdateSnapshot(OverlaySnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        if (!IsVisible || _hideWhenZero)
            return;

        if (snapshot.Stroke.Count >= 2 && CenterFeedbackCard.Visibility == Visibility.Visible)
            ClearCenterFeedback();

        RenderSnapshot(snapshot);
    }

    public void ShowCenterFeedback(ActionResult result)
    {
        if (!IsVisible || _hideWhenZero)
            return;

        bool isMeter = result.Percent.HasValue && result.Kind is "volume" or "brightness";
        CenterIconPath.Data = result.Kind switch
        {
            "brightness" => SunIcon,
            "volume" => (result.Percent ?? 0) <= 0.5 ? VolumeMuteIcon : VolumeIcon,
            "media" => MediaIcon,
            "keys" => KeysIcon,
            "launch" => LaunchIcon,
            "shape" => ShapeIcon,
            "error" => ErrorIcon,
            _ => ShapeIcon
        };
        CenterIconPath.Stroke = result.Kind == "error"
            ? new SolidColorBrush(Color.FromRgb(252, 165, 165))
            : Brushes.White;

        if (isMeter)
        {
            double pct = Math.Clamp(result.Percent!.Value, 0, 100);
            CenterValueText.Text = $"{Math.Round(pct)}%";
            CenterValueText.FontSize = 15;
            CenterBarTrack.Visibility = Visibility.Visible;

            double targetW = 118.0 * pct / 100.0;
            CenterBarFill.Background = result.Kind == "brightness" ? SliderFillMintBrush : SliderFillWhiteBrush;
            CenterBarFill.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(65))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
            CenterBarKnob.BeginAnimation(MarginProperty, new ThicknessAnimation(
                new Thickness(targetW - 5.5, 0, 0, 0), TimeSpan.FromMilliseconds(65))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            CenterValueText.Text = result.Message;
            CenterValueText.FontSize = 11.5;
            CenterBarTrack.Visibility = Visibility.Collapsed;
        }

        CenterFeedbackCard.Visibility = Visibility.Visible;
        CenterFeedbackCard.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(75)));

        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    public void FadeOutAndHide()
    {
        if (!IsVisible)
            return;

        _feedbackTimer.Stop();
        _hideWhenZero = true;
        _fadeTarget = 0.0;
        _fadeTimer.Start();
    }

    public void HideImmediately()
    {
        _fadeTimer.Stop();
        _feedbackTimer.Stop();
        _hideWhenZero = true;
        _fadeProgress = 0.0;
        _fadeTarget = 0.0;
        RootGrid.Opacity = 0.0;
        ClearCenterFeedback();
        if (IsVisible)
            Hide();
    }

    private void FadeTimer_Tick(object? sender, EventArgs e)
    {
        double step = _fadeTarget > _fadeProgress ? 0.22 : 0.16;
        if (Math.Abs(_fadeTarget - _fadeProgress) <= step)
        {
            _fadeProgress = _fadeTarget;
            RootGrid.Opacity = _fadeProgress;
            if (_overlayConfig.LiquidGlassUi)
                OverlayWindowHelper.UpdateOverlayAcrylicAlpha(this, TargetTintAlpha * _fadeProgress);
            _fadeTimer.Stop();
            if (_hideWhenZero && _fadeProgress <= 0.01)
                Hide();
        }
        else
        {
            _fadeProgress += _fadeTarget > _fadeProgress ? step : -step;
            RootGrid.Opacity = _fadeProgress;
            if (_overlayConfig.LiquidGlassUi)
                OverlayWindowHelper.UpdateOverlayAcrylicAlpha(this, TargetTintAlpha * _fadeProgress);
        }
    }

    private void ClearCenterFeedback()
    {
        _feedbackTimer.Stop();
        CenterFeedbackCard.BeginAnimation(OpacityProperty, null);
        CenterFeedbackCard.Opacity = 0;
        CenterFeedbackCard.Visibility = Visibility.Collapsed;
    }

    private void FadeOutCenterFeedback()
    {
        _feedbackTimer.Stop();
        var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200));
        anim.Completed += (_, _) =>
        {
            if (CenterFeedbackCard.Opacity <= 0.01)
                CenterFeedbackCard.Visibility = Visibility.Collapsed;
        };
        CenterFeedbackCard.BeginAnimation(OpacityProperty, anim);
    }

    private void PadCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_latestSnapshot is not null)
            RenderSnapshot(_latestSnapshot);
    }

    private void PositionOnCursorMonitor()
    {
        var mon = OverlayWindowHelper.GetCursorMonitorWorkArea();
        double aspect = _padHeightMm / Math.Max(1.0, _padWidthMm);

        double widthDip = Math.Clamp(_overlayConfig.WidthPx, 200, 680);
        double heightDip = widthDip * aspect;

        int wPx = (int)Math.Round(widthDip * mon.DpiScaleX);
        int hPx = (int)Math.Round(heightDip * mon.DpiScaleY);
        int edgePadPx = (int)Math.Round(10 * mon.DpiScaleX);
        int bottomGapPx = (int)Math.Round(8 * mon.DpiScaleY);

        int xPx;
        int yPx;
        switch ((_overlayConfig.Position ?? "bottom_center").ToLowerInvariant())
        {
            case "top_center":
                xPx = mon.WorkLeftPx + (mon.WorkWidthPx - wPx) / 2;
                yPx = mon.WorkTopPx + edgePadPx;
                break;
            case "top_left":
                xPx = mon.WorkLeftPx + edgePadPx;
                yPx = mon.WorkTopPx + edgePadPx;
                break;
            case "top_right":
                xPx = mon.WorkLeftPx + mon.WorkWidthPx - wPx - edgePadPx;
                yPx = mon.WorkTopPx + edgePadPx;
                break;
            case "bottom_left":
                xPx = mon.WorkLeftPx + edgePadPx;
                yPx = mon.WorkTopPx + mon.WorkHeightPx - hPx - bottomGapPx;
                break;
            case "bottom_right":
                xPx = mon.WorkLeftPx + mon.WorkWidthPx - wPx - edgePadPx;
                yPx = mon.WorkTopPx + mon.WorkHeightPx - hPx - bottomGapPx;
                break;
            case "center":
                xPx = mon.WorkLeftPx + (mon.WorkWidthPx - wPx) / 2;
                yPx = mon.WorkTopPx + (mon.WorkHeightPx - hPx) / 2;
                break;
            default:
                xPx = mon.WorkLeftPx + (mon.WorkWidthPx - wPx) / 2;
                yPx = mon.WorkTopPx + mon.WorkHeightPx - hPx - bottomGapPx;
                break;
        }

        if (!IsVisible)
        {
            Width = widthDip;
            Height = heightDip;
            Show();
        }

        OverlayWindowHelper.MoveTopMostNoActivatePx(this, xPx, yPx, wPx, hPx);
    }

    private void RenderSnapshot(OverlaySnapshot snapshot)
    {
        double w = PadCanvas.ActualWidth;
        double h = PadCanvas.ActualHeight;
        if (w < 10 || h < 10)
            return;

        bool acrylic = _overlayConfig.LiquidGlassUi;
        PadCanvas.Children.Clear();

        TouchContact? activeFinger = null;
        foreach (var c in snapshot.Contacts)
        {
            if (c.TipSwitch && c.Confidence)
            {
                activeFinger = c;
                break;
            }
        }

        foreach (var zone in snapshot.Zones.OrderBy(z => z.Priority))
        {
            bool isActive = snapshot.ActiveZoneId == zone.Id;
            // Exact edge-to-edge geometry matching the real 0..1 touch hitboxes (zero false gap).
            double x = zone.Rect.X * w;
            double y = zone.Rect.Y * h;
            double zw = Math.Max(2, zone.Rect.Width * w);
            double zh = Math.Max(2, zone.Rect.Height * h);

            var tile = new Rectangle
            {
                Width = zw,
                Height = zh,
                RadiusX = 0,
                RadiusY = 0,
                Fill = acrylic
                    ? (isActive ? GlassTileActiveFill : GlassTileFill)
                    : (isActive ? FlatTileActiveFill : FlatTileFill),
                Stroke = acrylic
                    ? (isActive ? GlassTileActiveBorder : GlassTileBorder)
                    : (isActive ? FlatTileActiveBorder : FlatTileBorder),
                StrokeThickness = isActive ? 1.2 : 0.75
            };
            Canvas.SetLeft(tile, x);
            Canvas.SetTop(tile, y);
            PadCanvas.Children.Add(tile);

            if (isActive && zone.Trigger == ZoneTrigger.Slide && activeFinger.HasValue)
            {
                DrawSliderKnob(zone, activeFinger.Value, x, y, zw, zh);
                continue;
            }

            var label = new TextBlock
            {
                Text = zone.DisplayLabel,
                Foreground = LabelBrush,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 8.4,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            if (zone.Trigger == ZoneTrigger.Slide && zone.Axis == SlideAxis.Vertical && zw < zh * 0.45)
            {
                label.RenderTransformOrigin = new Point(0.5, 0.5);
                label.RenderTransform = new RotateTransform(-90);
                label.Width = Math.Max(10, zh - 6);
                label.Measure(new System.Windows.Size(label.Width, 16));
                Canvas.SetLeft(label, x + (zw - label.Width) / 2.0);
                Canvas.SetTop(label, y + (zh - label.DesiredSize.Height) / 2.0);
            }
            else
            {
                label.Width = Math.Max(10, zw - 4);
                label.Measure(new System.Windows.Size(label.Width, zh));
                Canvas.SetLeft(label, x + 2);
                Canvas.SetTop(label, y + (zh - label.DesiredSize.Height) / 2.0);
            }
            PadCanvas.Children.Add(label);
        }

        if (snapshot.Stroke.Count >= 2)
        {
            var polyline = new Polyline
            {
                Stroke = StrokeBrush,
                StrokeThickness = 2.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            foreach (var pt in snapshot.Stroke)
                polyline.Points.Add(new Point(pt.X * w, pt.Y * h));
            PadCanvas.Children.Add(polyline);
        }

        bool hideDotForSlider = snapshot.ActiveZoneId is not null &&
            snapshot.Zones.Any(z => z.Id == snapshot.ActiveZoneId && z.Trigger == ZoneTrigger.Slide);

        if (!hideDotForSlider)
        {
            foreach (var c in snapshot.Contacts)
            {
                if (!c.TipSwitch || !c.Confidence)
                    continue;

                double cx = c.X * w;
                double cy = c.Y * h;

                var halo = new Ellipse { Width = 22, Height = 22, Fill = FingerHaloBrush };
                Canvas.SetLeft(halo, cx - 11);
                Canvas.SetTop(halo, cy - 11);
                PadCanvas.Children.Add(halo);

                var dot = new Ellipse
                {
                    Width = 11,
                    Height = 11,
                    Fill = FingerFillBrush,
                    Stroke = KnobStrokeBrush,
                    StrokeThickness = 0.6
                };
                Canvas.SetLeft(dot, cx - 5.5);
                Canvas.SetTop(dot, cy - 5.5);
                PadCanvas.Children.Add(dot);
            }
        }
    }

    private void DrawSliderKnob(ZoneConfig zone, TouchContact finger, double x, double y, double zw, double zh)
    {
        bool isVert = (zone.Axis ?? SlideAxis.Vertical) == SlideAxis.Vertical;
        const double railThick = 4.0;
        const double knobSize = 14.0;
        Brush fillBrush = zone.Id?.Contains("bright", StringComparison.OrdinalIgnoreCase) == true
            ? SliderFillMintBrush
            : SliderFillWhiteBrush;

        if (isVert)
        {
            double railX = x + (zw - railThick) / 2.0;
            double pad = 10.0;
            double trackTop = y + pad;
            double trackH = Math.Max(12, zh - pad * 2);
            double t = Math.Clamp((finger.Y - zone.Rect.Y) / Math.Max(0.01, zone.Rect.Height), 0.0, 1.0);
            double knobY = trackTop + t * trackH;

            var rail = new Rectangle { Width = railThick, Height = trackH, RadiusX = 2, RadiusY = 2, Fill = SliderRailBrush };
            Canvas.SetLeft(rail, railX);
            Canvas.SetTop(rail, trackTop);
            PadCanvas.Children.Add(rail);

            double fillH = Math.Max(0, trackTop + trackH - knobY);
            var fill = new Rectangle { Width = railThick, Height = fillH, RadiusX = 2, RadiusY = 2, Fill = fillBrush };
            Canvas.SetLeft(fill, railX);
            Canvas.SetTop(fill, knobY);
            PadCanvas.Children.Add(fill);

            var halo = new Ellipse { Width = 22, Height = 22, Fill = FingerHaloBrush };
            Canvas.SetLeft(halo, x + zw / 2.0 - 11);
            Canvas.SetTop(halo, knobY - 11);
            PadCanvas.Children.Add(halo);

            var knob = new Ellipse { Width = knobSize, Height = knobSize, Fill = KnobFillBrush, Stroke = KnobStrokeBrush, StrokeThickness = 0.8 };
            Canvas.SetLeft(knob, x + zw / 2.0 - knobSize / 2.0);
            Canvas.SetTop(knob, knobY - knobSize / 2.0);
            PadCanvas.Children.Add(knob);
        }
        else
        {
            double railY = y + (zh - railThick) / 2.0;
            double pad = 10.0;
            double trackLeft = x + pad;
            double trackW = Math.Max(12, zw - pad * 2);
            double t = Math.Clamp((finger.X - zone.Rect.X) / Math.Max(0.01, zone.Rect.Width), 0.0, 1.0);
            double knobX = trackLeft + t * trackW;

            var rail = new Rectangle { Width = trackW, Height = railThick, RadiusX = 2, RadiusY = 2, Fill = SliderRailBrush };
            Canvas.SetLeft(rail, trackLeft);
            Canvas.SetTop(rail, railY);
            PadCanvas.Children.Add(rail);

            var fill = new Rectangle { Width = Math.Max(0, knobX - trackLeft), Height = railThick, RadiusX = 2, RadiusY = 2, Fill = fillBrush };
            Canvas.SetLeft(fill, trackLeft);
            Canvas.SetTop(fill, railY);
            PadCanvas.Children.Add(fill);

            var halo = new Ellipse { Width = 22, Height = 22, Fill = FingerHaloBrush };
            Canvas.SetLeft(halo, knobX - 11);
            Canvas.SetTop(halo, y + zh / 2.0 - 11);
            PadCanvas.Children.Add(halo);

            var knob = new Ellipse { Width = knobSize, Height = knobSize, Fill = KnobFillBrush, Stroke = KnobStrokeBrush, StrokeThickness = 0.8 };
            Canvas.SetLeft(knob, knobX - knobSize / 2.0);
            Canvas.SetTop(knob, y + zh / 2.0 - knobSize / 2.0);
            PadCanvas.Children.Add(knob);
        }
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
