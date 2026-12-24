using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TrackDeck.Windows.Actions;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace TrackDeck.App;

/// <summary>
/// True Windows 11 Acrylic OSD pill adapting to the blurred colors behind it
/// (zero fixed background color, zero CopyFromScreen, smooth knob progress bar).
/// </summary>
public partial class ActionHudWindow : Window
{
    private const double WindowWidthDip = 256;
    private const double WindowHeightDip = 52;
    private const int BottomMarginPx = 36;
    private const double AcrylicTintAlpha = 0.28;

    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _fadeTimer;
    private double _fadeProgress;
    private double _fadeTarget;
    private bool _hideWhenZero;
    private bool _glassUi = true;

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
    private static readonly Geometry ActiveIcon = Geometry.Parse("M12,6 A6,6 0 1 1 11.99,6 Z");
    private static readonly Geometry ErrorIcon = Geometry.Parse("M12,3 L21,19 L3,19 Z M12,9 L12,13.5 M12,16.5 L12,16.6");

    private static readonly Brush FlatRootBrush = Freeze(new SolidColorBrush(Color.FromRgb(32, 34, 38)));
    private static readonly Brush MintBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)));

    public ActionHudWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _hideTimer.Tick += (_, _) => BeginFadeOut();

        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _fadeTimer.Tick += FadeTimer_Tick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayWindowHelper.MakeClickThroughNoActivate(this);
        OverlayWindowHelper.TryExcludeFromCapture(this);
        ApplyTheme();
    }

    public void SetLiquidGlassMode(bool enabled)
    {
        _glassUi = enabled;
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        OverlayWindowHelper.ApplyOverlayAcrylic(this, _glassUi, _glassUi ? AcrylicTintAlpha * Math.Max(0.15, _fadeProgress) : 0.0);
        RootGrid.Background = _glassUi ? Brushes.Transparent : FlatRootBrush;
        OuterBorder.BorderBrush = _glassUi
            ? Freeze(new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)))
            : Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)));
    }

    public void ShowResult(ActionResult result)
    {
        bool isMeter = result.Percent.HasValue && result.Kind is "volume" or "brightness";
        IconPath.Data = result.Kind switch
        {
            "active" => ActiveIcon,
            "brightness" => SunIcon,
            "volume" => (result.Percent ?? 0) <= 0.5 ? VolumeMuteIcon : VolumeIcon,
            "media" => MediaIcon,
            "keys" => KeysIcon,
            "launch" => LaunchIcon,
            "shape" => ShapeIcon,
            "error" => ErrorIcon,
            _ => ShapeIcon
        };
        IconPath.Fill = result.Kind == "active" ? MintBrush : Brushes.Transparent;
        IconPath.Stroke = result.Kind switch
        {
            "active" => MintBrush,
            "error" => new SolidColorBrush(Color.FromRgb(252, 165, 165)),
            _ => Brushes.White
        };

        if (isMeter)
        {
            BarContainer.Visibility = Visibility.Visible;
            PercentText.Visibility = Visibility.Visible;
            StatusText.Visibility = Visibility.Collapsed;

            double pct = Math.Clamp(result.Percent!.Value, 0, 100);
            PercentText.Text = $"{Math.Round(pct)}%";

            double trackWidth = BarContainer.ActualWidth > 10 ? BarContainer.ActualWidth : 152;
            double targetWidth = trackWidth * pct / 100.0;

            BarFill.Background = result.Kind == "brightness" ? MintBrush : Brushes.White;
            BarFill.BeginAnimation(WidthProperty, new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(70))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
            BarKnob.BeginAnimation(MarginProperty, new ThicknessAnimation(
                new Thickness(targetWidth - 6.0, 0, 0, 0), TimeSpan.FromMilliseconds(70))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            BarContainer.Visibility = Visibility.Collapsed;
            PercentText.Visibility = Visibility.Collapsed;
            StatusText.Visibility = Visibility.Visible;
            StatusText.Text = result.Message;
        }

        PositionOnCursorMonitor();

        _hideWhenZero = false;
        _hideTimer.Interval = TimeSpan.FromMilliseconds(result.Kind == "active" ? 950 : 1500);
        _hideTimer.Stop();
        _hideTimer.Start();
        _fadeTarget = 1.0;
        _fadeTimer.Start();
    }

    private void PositionOnCursorMonitor()
    {
        var mon = OverlayWindowHelper.GetCursorMonitorWorkArea();
        int widthPx = (int)Math.Round(WindowWidthDip * mon.DpiScaleX);
        int heightPx = (int)Math.Round(WindowHeightDip * mon.DpiScaleY);
        int xPx = mon.WorkLeftPx + (mon.WorkWidthPx - widthPx) / 2;
        int marginPx = (int)Math.Round(BottomMarginPx * mon.DpiScaleY);
        int yPx = mon.WorkTopPx + mon.WorkHeightPx - heightPx - marginPx;

        if (!IsVisible)
        {
            Width = WindowWidthDip;
            Height = WindowHeightDip;
            _fadeProgress = 0.0;
            RootGrid.Opacity = 0.0;
            Show();
            ApplyTheme();
        }

        OverlayWindowHelper.MoveTopMostNoActivatePx(this, xPx, yPx, widthPx, heightPx);
    }

    public void HideImmediately()
    {
        _hideTimer.Stop();
        _fadeTimer.Stop();
        _hideWhenZero = true;
        _fadeProgress = 0.0;
        _fadeTarget = 0.0;
        RootGrid.Opacity = 0.0;
        if (IsVisible)
            Hide();
    }

    private void BeginFadeOut()
    {
        _hideTimer.Stop();
        if (!IsVisible)
            return;

        _hideWhenZero = true;
        _fadeTarget = 0.0;
        _fadeTimer.Start();
    }

    private void FadeTimer_Tick(object? sender, EventArgs e)
    {
        double step = _fadeTarget > _fadeProgress ? 0.25 : 0.16;
        if (Math.Abs(_fadeTarget - _fadeProgress) <= step)
        {
            _fadeProgress = _fadeTarget;
            RootGrid.Opacity = _fadeProgress;
            if (_glassUi)
                OverlayWindowHelper.UpdateOverlayAcrylicAlpha(this, AcrylicTintAlpha * _fadeProgress);
            _fadeTimer.Stop();
            if (_hideWhenZero && _fadeProgress <= 0.01)
                Hide();
        }
        else
        {
            _fadeProgress += _fadeTarget > _fadeProgress ? step : -step;
            RootGrid.Opacity = _fadeProgress;
            if (_glassUi)
                OverlayWindowHelper.UpdateOverlayAcrylicAlpha(this, AcrylicTintAlpha * _fadeProgress);
        }
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
